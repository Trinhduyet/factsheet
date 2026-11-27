import { lazy, Suspense, useEffect, useRef, useState } from "react";
import { Copy, RefreshCw } from "lucide-react";
import { jsonRequest, PublishingError, publishingRequest, releaseUrl, versionLabel, type Release, type ValidationResult, type Version } from "./lib/publishing";

const CodeDiff = lazy(() => import("./MonacoWorkspace").then(module => ({ default: module.CodeDiff })));

export type DesignDocument = { template: string; style: string; bindings: string; charts: string };
export type DesignFile = keyof DesignDocument;

export const designFiles: { key: DesignFile; filename: string; label: string; language: string }[] = [
  { key: "template", filename: "template.scriban", label: "Template", language: "html" },
  { key: "style", filename: "style.css", label: "Styles", language: "css" },
  { key: "bindings", filename: "bindings.json", label: "Bindings", language: "json" },
  { key: "charts", filename: "charts.json", label: "Charts", language: "json" },
];

const control = "inline-flex h-8 items-center justify-center gap-1.5 rounded-md border border-slate-200 bg-white px-2.5 text-[11px] font-medium text-slate-700 hover:bg-slate-50 disabled:opacity-50";

export function DesignReleaseWorkspace({ companyCode, draft, dirty, draftBusy }: {
  companyCode: string;
  draft: DesignDocument;
  dirty: boolean;
  draftBusy: boolean;
}) {
  const base = `/api/designs/${encodeURIComponent(companyCode)}`;
  const [release, setRelease] = useState<Release | null>(null);
  const [versions, setVersions] = useState<Version[]>([]);
  const [selected, setSelected] = useState("");
  const [compareTo, setCompareTo] = useState("draft");
  const [comparison, setComparison] = useState<{ original: DesignDocument; modified: DesignDocument | null } | null>(null);
  const [file, setFile] = useState<DesignFile>("template");
  const [busy, setBusy] = useState<"load" | "validate" | "create" | "publish" | "rollback" | null>("load");
  const [notice, setNotice] = useState("");
  const [error, setError] = useState("");
  const [comparisonError, setComparisonError] = useState("");
  const [refresh, setRefresh] = useState(0);
  const fileMetadata = designFiles.find(item => item.key === file)!;

  useEffect(() => {
    const controller = new AbortController();
    setBusy("load");
    setError("");
    const init = { signal: controller.signal };
    void Promise.all([
      publishingRequest<Release>(releaseUrl(companyCode), init),
      publishingRequest<Version[]>(`${base}/versions`, init),
    ]).then(([manifest, availableVersions]) => {
      if (controller.signal.aborted) return;
      setRelease(manifest);
      setVersions(availableVersions);
      setSelected(current => availableVersions.some(item => item.version === current)
        ? current
        : manifest.designVersion ?? availableVersions[0]?.version ?? "");
    }).catch(cause => {
      if (!controller.signal.aborted) setError(cause instanceof Error ? cause.message : "Unable to load publishing versions.");
    }).finally(() => {
      if (!controller.signal.aborted) setBusy(null);
    });
    return () => controller.abort();
  }, [base, companyCode, refresh]);

  useEffect(() => {
    const controller = new AbortController();
    setComparison(null);
    setComparisonError("");
    if (!selected) return;
    const load = (version: string) => publishingRequest<DesignDocument>(
      `${base}/versions/${encodeURIComponent(version)}`, { signal: controller.signal },
    );
    void Promise.all([load(selected), compareTo === "draft" ? null : load(compareTo)]).then(([original, modified]) => {
      if (!controller.signal.aborted) setComparison({ original, modified });
    }).catch(cause => {
      if (!controller.signal.aborted) setComparisonError(cause instanceof Error ? cause.message : "Unable to load the comparison.");
    });
    return () => controller.abort();
  }, [base, selected, compareTo]);

  const validateOrCreate = async (action: "validate" | "create") => {
    if (busy || draftBusy || action === "create" && dirty) return;
    setBusy(action);
    setError("");
    setNotice("");
    try {
      if (action === "validate") {
        await publishingRequest<ValidationResult>(`${base}/validate`, jsonRequest("POST", draft));
        setNotice("Design validation passed.");
      } else {
        const created = await publishingRequest<Version>(`${base}/versions`, jsonRequest("POST", { document: draft }));
        setVersions(current => [created, ...current]);
        setSelected(created.version);
        setNotice(`Created design version ${created.version}. Review its source before publishing.`);
      }
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Unable to prepare this design version.");
    } finally {
      setBusy(null);
    }
  };

  const changePublished = async (action: "publish" | "rollback") => {
    if (busy || !release || !selected || selected === release.designVersion || !comparison) return;
    setBusy(action);
    setError("");
    setNotice("");
    try {
      const manifest = await publishingRequest<Release>(`${base}/${action}`, jsonRequest("POST", {
        version: selected,
        expectedReleaseVersion: release.releaseVersion,
      }));
      setRelease(manifest);
      setNotice(action === "rollback" ? `Restored design version ${selected}.` : `Published design version ${selected}.`);
    } catch (cause) {
      if (cause instanceof PublishingError && cause.status === 409) {
        setRelease(null);
        setRefresh(value => value + 1);
        setNotice("The company release changed. Review the refreshed publication state before trying again.");
      } else {
        setError(cause instanceof Error ? cause.message : "Unable to update the published design.");
      }
    } finally {
      setBusy(null);
    }
  };

  const canActivate = Boolean(selected && comparison && release && selected !== release.designVersion && !busy);

  return <div className="space-y-4 p-4">
    <section className="space-y-3" aria-label="Design publishing controls">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div>
          <h3 className="text-sm font-semibold text-slate-900">Design versions</h3>
          <p className="mt-0.5 text-xs text-slate-500">{release?.designVersion ? `Active design ${release.designVersion}` : "No active design"}</p>
        </div>
        <button type="button" className={control} disabled={Boolean(busy)} onClick={() => { setNotice(""); setRefresh(value => value + 1); }}>
          <RefreshCw size={12} />Refresh
        </button>
      </div>
      <div className="flex flex-wrap items-center gap-2">
        <button type="button" className={control} disabled={Boolean(busy || draftBusy)} onClick={() => void validateOrCreate("validate")}>Validate draft</button>
        <button type="button" className={control} disabled={Boolean(busy || draftBusy || dirty)} onClick={() => void validateOrCreate("create")}>Create version from saved draft</button>
        {dirty && <span className="text-xs text-amber-700">Save your edits to create a version.</span>}
      </div>
      {busy && <p role="status" className="text-xs text-slate-500">{busy === "load" ? "Loading versions…" : "Working…"}</p>}
      {(error || notice) && <p role={error ? "alert" : "status"} className={`rounded-md px-3 py-2 text-xs ${error ? "bg-rose-50 text-rose-700" : "bg-slate-100 text-slate-700"}`}>{error || notice}</p>}
      {versions.length > 0 && <>
        <div className="grid gap-2 sm:grid-cols-2">
          <label className="space-y-1 text-xs font-medium text-slate-700">
            <span>Design version</span>
            <select value={selected} disabled={Boolean(busy)} onChange={event => { setSelected(event.target.value); setComparison(null); }} className={`${control} block w-full`}>
              {versions.map(item => <option key={item.version} value={item.version}>{versionLabel(item, release?.designVersion)}</option>)}
            </select>
          </label>
          <label className="space-y-1 text-xs font-medium text-slate-700">
            <span>Compare with</span>
            <select value={compareTo} disabled={Boolean(busy)} onChange={event => { setCompareTo(event.target.value); setComparison(null); }} className={`${control} block w-full`}>
              <option value="draft">Current draft</option>
              {versions.map(item => <option key={item.version} value={item.version}>{item.version}{item.version === release?.designVersion ? " (active)" : ""}</option>)}
            </select>
          </label>
        </div>
        <div className="flex flex-wrap items-center gap-2">
          <label className="flex items-center gap-2 text-xs text-slate-600">
            File
            <select value={file} onChange={event => setFile(event.target.value as DesignFile)} className={control}>
              {designFiles.map(item => <option key={item.key} value={item.key}>{item.filename}</option>)}
            </select>
          </label>
          <button type="button" className={`${control} border-emerald-200 text-emerald-800`} disabled={!canActivate} onClick={() => void changePublished("publish")}>Publish selected version</button>
          <button type="button" className={control} disabled={!canActivate || !release?.designVersion} onClick={() => void changePublished("rollback")}>Roll back to selected version</button>
        </div>
        {comparisonError && <p role="alert" className="text-xs text-rose-700">{comparisonError}</p>}
        {comparison && <div className="overflow-hidden rounded-lg border border-slate-200">
          <Suspense fallback={<div className="p-4 text-xs text-slate-500">Loading source comparison…</div>}>
            <CodeDiff
              key={JSON.stringify([companyCode, selected, compareTo, file])}
              height="400px"
              language={fileMetadata.language}
              original={comparison.original[file]}
              modified={(comparison.modified ?? draft)[file]}
            />
          </Suspense>
        </div>}
      </>}
    </section>
    {release?.designVersion && <IframeSnippet companyCode={companyCode} />}
  </div>;
}

function IframeSnippet({ companyCode }: { companyCode: string }) {
  const [language, setLanguage] = useState("en");
  const [copyStatus, setCopyStatus] = useState("");
  const textarea = useRef<HTMLTextAreaElement>(null);
  const lang = language.trim();
  const valid = /^[a-z]{2,3}(?:-[a-z0-9]{2,8}){0,3}$/i.test(lang);
  const url = `${window.location.origin}/embed/${encodeURIComponent(companyCode)}/${encodeURIComponent(lang)}`;
  const snippet = valid ? `<iframe src="${url}" title="Company factsheet" width="100%" height="600" style="border:0" referrerpolicy="origin"></iframe>
<script>
(() => {
  const frame = document.currentScript.previousElementSibling;
  const origin = new URL(frame.src).origin;
  window.addEventListener("message", event => {
    if (event.origin !== origin || event.source !== frame.contentWindow) return;
    const data = event.data;
    if (data?.type !== "factsheet.resize" || !Number.isInteger(data.height)) return;
    if (data.height >= 1 && data.height <= 100000) frame.height = String(data.height);
  });
})();
</script>` : "";

  const copy = async () => {
    try {
      await navigator.clipboard.writeText(snippet);
      setCopyStatus("Copied iframe snippet.");
    } catch {
      textarea.current?.focus();
      textarea.current?.select();
      setCopyStatus("Snippet selected. Use your browser’s copy shortcut.");
    }
  };

  return <section className="space-y-3 rounded-lg border border-slate-200 bg-slate-50 p-3" aria-label="Public iframe">
    <div className="flex flex-wrap items-end justify-between gap-2">
      <div>
        <h3 className="text-sm font-semibold text-slate-900">Public iframe</h3>
        <p className="mt-1 text-xs text-slate-500">The embedding site’s origin must be allowed in the frame policy.</p>
      </div>
      <label className="flex items-center gap-2 text-xs text-slate-600">
        Language
        <input value={language} maxLength={30} onChange={event => { setLanguage(event.target.value); setCopyStatus(""); }} className={`${control} w-24 font-mono`} />
      </label>
    </div>
    {valid ? <>
      <a href={url} target="_blank" rel="noreferrer" className="block break-all text-xs font-medium text-emerald-800 underline">{url}</a>
      <textarea ref={textarea} value={snippet} readOnly spellCheck={false} aria-label="Embeddable iframe snippet" className="min-h-28 w-full rounded-md border border-slate-200 bg-white p-2 font-mono text-[11px] text-slate-700" />
      <div className="flex items-center gap-2">
        <button type="button" className={control} onClick={() => void copy()}><Copy size={13} />Copy iframe snippet</button>
        {copyStatus && <span role="status" className="text-xs text-slate-600">{copyStatus}</span>}
      </div>
    </> : <p role="alert" className="text-xs text-rose-700">Enter a language tag such as en, en-GB, or zh-Hant-TW.</p>}
  </section>;
}
