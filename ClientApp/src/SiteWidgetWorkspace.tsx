import { useEffect, useRef, useState } from "react";
import { Copy, ExternalLink, Globe, RefreshCw } from "lucide-react";
import { Link } from "react-router-dom";
import { publishingRequest, releaseUrl, type Release } from "./lib/publishing";

const control = "inline-flex h-9 items-center justify-center gap-2 rounded-lg border border-slate-200 bg-white px-3 text-xs font-medium text-slate-700 transition hover:bg-slate-50 disabled:opacity-50";

export function SiteWidgetWorkspace({ companyCode }: { companyCode: string }) {
  const [release, setRelease] = useState<Release | null>(null);
  const [loading, setLoading] = useState(true);
  const [refreshKey, setRefreshKey] = useState(0);
  const [error, setError] = useState("");

  useEffect(() => {
    const controller = new AbortController();
    setLoading(true);
    setError("");
    void publishingRequest<Release>(releaseUrl(companyCode), { signal: controller.signal })
      .then(value => { if (!controller.signal.aborted) setRelease(value); })
      .catch(cause => { if (!controller.signal.aborted) setError(cause instanceof Error ? cause.message : "Unable to load the published factsheet."); })
      .finally(() => { if (!controller.signal.aborted) setLoading(false); });
    return () => controller.abort();
  }, [companyCode, refreshKey]);

  return <div className="mt-7 grid gap-5 xl:grid-cols-[minmax(0,1.3fr)_minmax(300px,0.7fr)]">
    <section className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm sm:p-6" aria-label="Site Widget setup">
      <div className="flex flex-wrap items-start justify-between gap-4">
        <div className="flex items-start gap-3">
          <span className="grid size-10 shrink-0 place-items-center rounded-xl bg-emerald-50 text-emerald-800"><Globe size={19} /></span>
          <div>
            <h2 className="text-base font-semibold text-slate-900">Embed your published Factsheet</h2>
            <p className="mt-1 max-w-xl text-sm leading-6 text-slate-500">Add the iframe snippet to your website’s CMS or page source. It follows the latest published design and dataset release for this company.</p>
          </div>
        </div>
        <button type="button" className={control} disabled={loading} onClick={() => setRefreshKey(value => value + 1)}><RefreshCw size={14} />Refresh status</button>
      </div>

      <div className="mt-6 rounded-xl border border-slate-200 bg-slate-50 p-4">
        <h3 className="text-xs font-semibold uppercase tracking-[0.12em] text-slate-500">Publication status</h3>
        {loading ? <p role="status" className="mt-3 text-sm text-slate-500">Loading release status…</p> : error ? <div role="alert" className="mt-3 rounded-lg border border-rose-200 bg-rose-50 px-3 py-2 text-sm text-rose-700">{error}</div> : release?.designVersion ? <dl className="mt-3 grid gap-x-8 gap-y-2 text-sm sm:grid-cols-2">
          <div><dt className="text-xs text-slate-500">Published design</dt><dd className="mt-0.5 break-all font-mono text-slate-800">{release.designVersion}</dd></div>
          <div><dt className="text-xs text-slate-500">Release version</dt><dd className="mt-0.5 break-all font-mono text-slate-800">{release.releaseVersion}</dd></div>
          <div><dt className="text-xs text-slate-500">Last published</dt><dd className="mt-0.5 text-slate-800">{release.publishedAt ? new Date(release.publishedAt).toLocaleString() : "—"}</dd></div>
          <div><dt className="text-xs text-slate-500">Published by</dt><dd className="mt-0.5 text-slate-800">{release.publishedBy || "—"}</dd></div>
        </dl> : <div className="mt-3">
          <p className="text-sm font-medium text-slate-800">No design has been published yet.</p>
          <p className="mt-1 text-xs leading-5 text-slate-500">Publish a design version first. The public widget becomes available after a successful release.</p>
          <Link to={`/designer/${encodeURIComponent(companyCode)}`} className="mt-3 inline-flex items-center gap-1.5 text-xs font-semibold text-emerald-800 hover:text-emerald-900">Open Designer <ExternalLink size={12} /></Link>
        </div>}
      </div>

      {!loading && !error && release?.designVersion && <IframeSnippet key={companyCode} companyCode={companyCode} />}
    </section>

    <aside className="h-fit rounded-2xl border border-slate-200 bg-white p-5 shadow-sm" aria-label="Widget instructions">
      <h2 className="text-sm font-semibold text-slate-900">Before embedding</h2>
      <ol className="mt-3 space-y-3 text-xs leading-5 text-slate-600">
        <li className="flex gap-2"><span className="grid size-5 shrink-0 place-items-center rounded-full bg-slate-100 text-[10px] font-semibold text-slate-700">1</span><span>Publish the design and the financial dataset versions it uses.</span></li>
        <li className="flex gap-2"><span className="grid size-5 shrink-0 place-items-center rounded-full bg-slate-100 text-[10px] font-semibold text-slate-700">2</span><span>Allow the website’s exact origin in the Factsheet frame policy.</span></li>
        <li className="flex gap-2"><span className="grid size-5 shrink-0 place-items-center rounded-full bg-slate-100 text-[10px] font-semibold text-slate-700">3</span><span>Copy the snippet and paste it into the website CMS embed or HTML block.</span></li>
      </ol>
      <p className="mt-4 rounded-lg bg-slate-50 p-3 text-[11px] leading-5 text-slate-500">The iframe URL stays stable when the design or published data is updated.</p>
    </aside>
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

  return <section className="mt-5 space-y-3 rounded-xl border border-slate-200 p-4" aria-label="Public site widget">
    <div className="flex flex-wrap items-end justify-between gap-3">
      <div>
        <h3 className="text-sm font-semibold text-slate-900">Site Widget snippet</h3>
        <p className="mt-1 text-xs text-slate-500">The embedding site’s origin must be allowed in the frame policy.</p>
      </div>
      <label className="flex items-center gap-2 text-xs text-slate-600">Language
        <input value={language} maxLength={30} onChange={event => { setLanguage(event.target.value); setCopyStatus(""); }} className="h-9 w-28 rounded-lg border border-slate-200 px-2.5 font-mono text-xs outline-none focus:border-emerald-600" aria-label="Widget language" />
      </label>
    </div>
    {valid ? <>
      <a href={url} target="_blank" rel="noreferrer" className="inline-flex max-w-full items-center gap-1.5 break-all text-xs font-medium text-emerald-800 underline">{url}<ExternalLink className="shrink-0" size={12} /></a>
      <textarea ref={textarea} value={snippet} readOnly spellCheck={false} aria-label="Embeddable site widget snippet" className="min-h-36 w-full rounded-lg border border-slate-200 bg-slate-50 p-3 font-mono text-[11px] leading-5 text-slate-700" />
      <div className="flex flex-wrap items-center gap-2">
        <button type="button" className={control} onClick={() => void copy()}><Copy size={14} />Copy snippet</button>
        {copyStatus && <span role="status" className="text-xs text-slate-600">{copyStatus}</span>}
      </div>
    </> : <p role="alert" className="text-xs text-rose-700">Enter a language tag such as en, en-GB, or zh-Hant-TW.</p>}
  </section>;
}
