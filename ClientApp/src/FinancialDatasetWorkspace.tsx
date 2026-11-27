import { useEffect, useState } from "react";
import { Database, RefreshCw, Send, Upload } from "lucide-react";
import { jsonRequest, PublishingError, publishingRequest, releaseUrl, versionLabel, type Release, type ValidationResult, type Version } from "./lib/publishing";

type Dataset = { code: string; version: string; data: unknown };
type DatasetDraft = { json: string };
type WorkbookImport = DatasetDraft & { worksheet: string; rowCount: number };

const emptyDataset = '{\n  "rows": []\n}';
const button = "inline-flex h-9 items-center justify-center gap-2 rounded-lg border border-slate-200 bg-white px-3 text-xs font-medium text-slate-700 hover:bg-slate-50 disabled:opacity-50";
const editor = "w-full rounded-lg border border-slate-200 bg-[#101820] p-4 font-mono text-xs leading-6 text-slate-100 outline-none focus:border-emerald-500";

export function FinancialDatasetWorkspace({ companyCode }: { companyCode: string }) {
  return <div key={companyCode} className="mt-8 space-y-6">
    <DatasetEditor companyCode={companyCode} />
    <CompanyContentEditor companyCode={companyCode} />
  </div>;
}

function DatasetEditor({ companyCode }: { companyCode: string }) {
  const [datasetCode, setDatasetCode] = useState("annual");
  const [datasetInput, setDatasetInput] = useState("annual");
  const [json, setJson] = useState(emptyDataset);
  const [savedJson, setSavedJson] = useState<string | null>(null);
  const [release, setRelease] = useState<Release | null>(null);
  const [versions, setVersions] = useState<Version[]>([]);
  const [selected, setSelected] = useState("");
  const [busy, setBusy] = useState<"load" | "refresh" | "import" | "save" | "validate" | "create" | "inspect" | "publish" | "rollback" | null>("load");
  const [workbook, setWorkbook] = useState<File | null>(null);
  const [worksheet, setWorksheet] = useState("");
  const [message, setMessage] = useState("");
  const [error, setError] = useState("");
  const [draftLoadFailed, setDraftLoadFailed] = useState(false);
  const [reload, setReload] = useState(0);
  const base = `/api/datasets/${encodeURIComponent(companyCode)}/${encodeURIComponent(datasetCode)}`;
  const activeVersion = Object.hasOwn(release?.datasetVersions ?? {}, datasetCode) ? release?.datasetVersions[datasetCode] : undefined;
  const unsaved = json !== (savedJson ?? emptyDataset);
  const editable = !draftLoadFailed && busy !== "load";
  const validCode = /^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$/.test(datasetInput.trim());

  useEffect(() => {
    const controller = new AbortController();
    const init = { signal: controller.signal };
    setBusy("load");
    setDraftLoadFailed(false);
    setRelease(null);
    setVersions([]);
    setSelected("");
    setError("");
    setMessage("");
    setSavedJson(null);
    setJson(emptyDataset);
    const draft = publishingRequest<DatasetDraft>(`${base}/draft`, init).catch(cause => {
      if (cause instanceof PublishingError && cause.status === 404) return null;
      throw cause;
    });
    void Promise.all([
      draft,
      publishingRequest<Release>(releaseUrl(companyCode), init),
      publishingRequest<Version[]>(`${base}/versions`, init),
    ]).then(([activeDraft, manifest, availableVersions]) => {
      if (controller.signal.aborted) return;
      setSavedJson(activeDraft?.json ?? null);
      setJson(activeDraft?.json ?? emptyDataset);
      setRelease(manifest);
      setVersions(availableVersions);
      const active = Object.hasOwn(manifest.datasetVersions, datasetCode) ? manifest.datasetVersions[datasetCode] : undefined;
      setSelected(active ?? availableVersions[0]?.version ?? "");
    }).catch(cause => {
      if (controller.signal.aborted) return;
      setDraftLoadFailed(true);
      setError(cause instanceof Error ? cause.message : "Unable to open this dataset.");
    }).finally(() => {
      if (!controller.signal.aborted) setBusy(null);
    });
    return () => controller.abort();
  }, [base, companyCode, datasetCode, reload]);

  const refreshVersions = async (message = "") => {
    setBusy("refresh");
    setRelease(null);
    setError("");
    setMessage(message);
    try {
      const [manifest, availableVersions] = await Promise.all([
        publishingRequest<Release>(releaseUrl(companyCode)),
        publishingRequest<Version[]>(`${base}/versions`),
      ]);
      setRelease(manifest);
      setVersions(availableVersions);
      setSelected(current => availableVersions.some(item => item.version === current)
        ? current
        : availableVersions[0]?.version ?? "");
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Unable to refresh dataset versions.");
    } finally {
      setBusy(null);
    }
  };

  const run = async (action: "save" | "validate" | "create" | "inspect" | "publish" | "rollback") => {
    if (busy || draftLoadFailed) return;
    setBusy(action);
    setMessage("");
    setError("");
    try {
      switch (action) {
        case "save":
          await publishingRequest<DatasetDraft>(`${base}/draft`, jsonRequest("PUT", { json }));
          setSavedJson(json);
          setMessage("Dataset draft saved.");
          break;
        case "validate":
          await publishingRequest<ValidationResult>(`${base}/validate`, jsonRequest("POST", { json }));
          setMessage("Dataset validation passed.");
          break;
        case "create": {
          if (savedJson === null || unsaved) return;
          const created = await publishingRequest<Version>(`${base}/versions`, jsonRequest("POST", { json: savedJson }));
          setVersions(current => [created, ...current]);
          setSelected(created.version);
          setMessage(`Created dataset version ${created.version}.`);
          break;
        }
        case "inspect": {
          const result = await publishingRequest<Dataset>(`${base}/versions/${encodeURIComponent(selected)}`);
          setJson(JSON.stringify(result.data, null, 2));
          setMessage(`Loaded version ${selected} into the editor. Save it to update the draft.`);
          break;
        }
        case "publish":
        case "rollback": {
          if (!release || !selected) return;
          const manifest = await publishingRequest<Release>(`${base}/${action}`, jsonRequest("POST", {
            version: selected,
            expectedReleaseVersion: release.releaseVersion,
          }));
          setRelease(manifest);
          setMessage(action === "rollback" ? `Restored dataset version ${selected}.` : `Published dataset version ${selected}.`);
          break;
        }
      }
    } catch (cause) {
      if ((action === "publish" || action === "rollback") && cause instanceof PublishingError && cause.status === 409) {
        await refreshVersions("The company release changed. Review the refreshed publication state before trying again.");
      } else {
        setError(cause instanceof Error ? cause.message : "Unable to update the dataset.");
      }
    } finally {
      setBusy(null);
    }
  };

  const importWorkbook = async () => {
    if (busy || !editable || !workbook || unsaved) return;
    setBusy("import");
    setError("");
    setMessage("");
    try {
      const form = new FormData();
      form.set("file", workbook);
      if (worksheet.trim()) form.set("worksheet", worksheet);
      const result = await publishingRequest<WorkbookImport>(`${base}/import`, { method: "POST", body: form });
      setJson(result.json);
      setMessage(`Imported ${result.rowCount} data rows from ${result.worksheet}. Review and save the dataset draft.`);
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Unable to import this workbook.");
    } finally {
      setBusy(null);
    }
  };

  const canActivate = Boolean(!busy && release && selected && selected !== activeVersion);

  return <section className="overflow-hidden rounded-xl border border-slate-200 bg-white shadow-sm">
    <div className="flex flex-wrap items-center justify-between gap-3 border-b border-slate-100 px-5 py-4">
      <div>
        <h2 className="text-sm font-semibold text-slate-900">Financial dataset publishing</h2>
        <p className="mt-1 text-xs text-slate-500">Edit a JSON draft and choose which immutable version appears on the factsheet.</p>
      </div>
      <form className="flex flex-wrap items-end gap-2" onSubmit={event => {
        event.preventDefault();
        if (!busy && validCode && !unsaved) setDatasetCode(datasetInput.trim());
      }}>
        <label className="grid gap-1 text-xs font-medium text-slate-700">
          Dataset code
          <input value={datasetInput} maxLength={64} onChange={event => setDatasetInput(event.target.value)} className={`${button} w-40 font-mono`} />
        </label>
        <button type="submit" disabled={Boolean(busy || !validCode || unsaved || datasetInput.trim() === datasetCode)} className={button}>
          <Database size={14} />Open dataset
        </button>
      </form>
    </div>
    <div className="space-y-4 p-5">
      <form className="flex flex-wrap items-end gap-3 rounded-lg border border-slate-200 bg-slate-50 p-3" onSubmit={event => {
        event.preventDefault();
        void importWorkbook();
      }}>
        <label className="grid gap-1 text-xs font-medium text-slate-700">
          Excel workbook
          <input type="file" accept=".xlsx,application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" disabled={Boolean(busy || !editable)}
            onChange={event => setWorkbook(event.target.files?.[0] ?? null)}
            className="w-full max-w-64 rounded-lg text-xs file:mr-2 file:rounded-lg file:border-0 file:bg-white file:px-3 file:py-2 file:text-xs file:font-medium file:text-slate-700 disabled:opacity-50" />
        </label>
        <label className="grid gap-1 text-xs font-medium text-slate-700">
          Worksheet name (optional)
          <input value={worksheet} maxLength={31} placeholder="First worksheet" disabled={Boolean(busy || !editable)}
            onChange={event => setWorksheet(event.target.value)} className={`${button} w-40`} />
        </label>
        <button type="submit" disabled={Boolean(busy || !editable || !workbook || unsaved)} className={button}>
          <Upload size={14} />Import workbook
        </button>
      </form>
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h3 className="text-sm font-semibold text-slate-800">Draft for <span className="font-mono">{datasetCode}</span></h3>
        <span className="text-xs text-slate-500">{unsaved ? "Save or reset edits before switching datasets." : savedJson === null ? "No saved draft" : "Draft saved"}</span>
      </div>
      <textarea aria-label="Dataset JSON" spellCheck={false} disabled={!editable || busy === "import"} value={json} onChange={event => setJson(event.target.value)} className={`${editor} min-h-[340px] disabled:opacity-60`} />
      <div className="flex flex-wrap items-center gap-2">
        <button type="button" className={button} disabled={Boolean(busy || !editable)} onClick={() => void run("validate")}>Validate JSON</button>
        <button type="button" className={button} disabled={Boolean(busy || !editable || savedJson === json)} onClick={() => void run("save")}>Save dataset draft</button>
        <button type="button" className={button} disabled={Boolean(busy || !editable || !unsaved)} onClick={() => { setJson(savedJson ?? emptyDataset); setMessage(""); setError(""); }}>Reset edits</button>
        <button type="button" className={button} disabled={Boolean(busy || !editable || savedJson === null || unsaved)} onClick={() => void run("create")}>Create version from saved draft</button>
      </div>
      <div className="space-y-3 border-t border-slate-100 pt-4">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <div>
            <h3 className="text-sm font-semibold text-slate-800">Dataset versions</h3>
            <p className="mt-1 text-xs text-slate-500">{activeVersion ? `Active dataset ${activeVersion}` : "No active dataset version"}</p>
          </div>
          <button type="button" className={button} disabled={Boolean(busy)} onClick={() => {
            if (draftLoadFailed) setReload(value => value + 1);
            else void refreshVersions();
          }}>
            <RefreshCw size={14} />{draftLoadFailed ? "Retry opening dataset" : "Refresh versions"}
          </button>
        </div>
        {versions.length > 0 && <div className="flex flex-wrap items-end gap-2">
          <label className="grid max-w-full gap-1 text-xs font-medium text-slate-700">
            Dataset version
            <select className={`${button} w-full font-mono`} value={selected} disabled={Boolean(busy)} onChange={event => setSelected(event.target.value)}>
              {versions.map(item => <option key={item.version} value={item.version}>{versionLabel(item, activeVersion)}</option>)}
            </select>
          </label>
          <button type="button" className={button} disabled={Boolean(busy || !selected || unsaved)} onClick={() => void run("inspect")}>Load version into editor</button>
          <button type="button" className={`${button} border-emerald-200 text-emerald-800`} disabled={!canActivate} onClick={() => void run("publish")}><Send size={14} />Publish selected version</button>
          <button type="button" className={button} disabled={!canActivate || !activeVersion} onClick={() => void run("rollback")}>Roll back to selected version</button>
        </div>}
      </div>
      {busy && <p role="status" className="text-xs text-slate-500">{busy === "load" ? "Opening dataset…" : "Working…"}</p>}
      {(error || message) && <p role={error ? "alert" : "status"} className={`rounded-lg px-3 py-2 text-xs ${error ? "bg-rose-50 text-rose-700" : "bg-slate-100 text-slate-700"}`}>{error || message}</p>}
    </div>
  </section>;
}

function CompanyContentEditor({ companyCode }: { companyCode: string }) {
  const [json, setJson] = useState("{}");
  const [busy, setBusy] = useState(true);
  const [message, setMessage] = useState("");
  const [error, setError] = useState("");
  const url = `/api/companies/${encodeURIComponent(companyCode)}/content`;

  useEffect(() => {
    const controller = new AbortController();
    void publishingRequest<Record<string, unknown>>(url, { signal: controller.signal }).then(content => {
      if (!controller.signal.aborted) setJson(JSON.stringify(content, null, 2));
    }).catch(cause => {
      if (!controller.signal.aborted) setError(cause instanceof Error ? cause.message : "Unable to load company content.");
    }).finally(() => {
      if (!controller.signal.aborted) setBusy(false);
    });
    return () => controller.abort();
  }, [url]);

  const save = async () => {
    setBusy(true);
    setError("");
    setMessage("");
    try {
      const content = JSON.parse(json) as unknown;
      if (content === null || Array.isArray(content) || typeof content !== "object") throw new Error("Company content must be a JSON object.");
      await publishingRequest(url, jsonRequest("PUT", { content }));
      setMessage("Company content saved.");
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Unable to save company content.");
    } finally {
      setBusy(false);
    }
  };

  return <section className="overflow-hidden rounded-xl border border-slate-200 bg-white shadow-sm">
    <div className="border-b border-slate-100 px-5 py-4">
      <h2 className="text-sm font-semibold text-slate-900">Company factsheet content</h2>
      <p className="mt-1 text-xs text-slate-500">Templates can read this JSON object through <code>content.data</code>.</p>
    </div>
    <div className="space-y-3 p-5">
      <textarea spellCheck={false} value={json} disabled={busy} onChange={event => setJson(event.target.value)} className={`${editor} min-h-[220px] disabled:opacity-60`} aria-label="Company factsheet content JSON" />
      <div className="flex flex-wrap items-center gap-3">
        <button type="button" className={button} disabled={busy} onClick={() => void save()}>Save content</button>
        {error && <span role="alert" className="text-xs text-rose-700">{error}</span>}
        {message && <span role="status" className="text-xs text-emerald-800">{message}</span>}
      </div>
    </div>
  </section>;
}
