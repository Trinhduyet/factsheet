import { useEffect, useMemo, useState, type FormEvent, type ReactNode } from "react";
import { Link, NavLink, Navigate, Route, Routes, useLocation, useNavigate, useParams } from "react-router-dom";
import {
  ArrowUpRight,
  BarChart3,
  Building2,
  Check,
  ChevronDown,
  CircleHelp,
  FileSpreadsheet,
  LayoutTemplate,
  MoreHorizontal,
  Plus,
  Search,
  Settings2,
  Sparkles,
  X,
} from "lucide-react";
import { Button } from "@/components/ui/button";
import { Card, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { DesignerWorkspace } from "./DesignerWorkspace";
import { FinancialDatasetWorkspace } from "./FinancialDatasetWorkspace";
import type { SignedInUser } from "./ManagementSession";

type Company = {
  companyCode: string;
  name: string;
  description: string | null;
  createdAt: string;
  updatedAt: string;
};

type CompanyInput = Pick<Company, "companyCode" | "name" | "description">;

type MarketIdentity = {
  companyCode: string;
  companyName: string | null;
  shareName: string | null;
  instrumentId: number;
  symbol: string | null;
  isin: string | null;
  market: string | null;
  currency: string | null;
  numberOfShares: number | null;
  dataTimestamp: string | null;
};

type MarketQuote = {
  companyCode: string;
  instrumentId: number;
  symbol: string | null;
  isin: string | null;
  market: string | null;
  currency: string | null;
  sharePrice: number | null;
  previousClose: number | null;
  change: number | null;
  changePercentage: number | null;
  volume: number | null;
  open: number | null;
  high: number | null;
  low: number | null;
  officialClose: number | null;
  dataTimestamp: string | null;
  officialCloseTimestamp: string | null;
};

type MarketResolution = { companyCode: string; companyName: string | null; instrumentId: number | null; availableInstrumentIds: number[]; requiresManualSelection: boolean };
type MarketValidation = { details: MarketIdentity; quote: MarketQuote; resolution: MarketResolution | null; configurationResolverUnavailable: boolean };
type MarketSettings = { companyCode: string; instrumentId: number; validatedAt: string; companyName: string | null; symbol: string | null; isin: string | null; market: string | null; currency: string | null };
type HistoryPoint = { timestamp: string | null; open: number | null; high: number | null; low: number | null; close: number | null; volume: number | null };
type MarketHistory = { companyCode: string; instrumentId: number; from: string; to: string; points: HistoryPoint[] };

const displayValue = (value: string | number | null | undefined) => value === null || value === undefined || value === "" ? "—" : String(value);
const displayDate = (value: string | null | undefined) => value ? new Intl.DateTimeFormat(undefined, { dateStyle: "medium", timeStyle: "short", timeZone: "UTC" }).format(new Date(value)) + " UTC" : "—";

async function api<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await fetch(path, {
    ...init,
    headers: { "Content-Type": "application/json", ...init?.headers },
  });
  if (!response.ok) {
    const body = await response.json().catch(() => null) as Record<string, unknown> | null;
    const errors = body?.errors;
    const validationDetails = Array.isArray(errors)
      ? errors.join(" ")
      : errors && typeof errors === "object"
        ? Object.values(errors as Record<string, unknown>).flat().join(" ")
        : "";
    const details = validationDetails || body?.message || body?.detail;
    throw new Error(typeof details === "string" && details ? details : `Request failed (${response.status}).`);
  }
  if (response.status === 204) return undefined as T;
  return response.json() as Promise<T>;
}

function App({ user, signOut }: { user: SignedInUser; signOut: () => Promise<void> }) {
  const [companies, setCompanies] = useState<Company[]>([]);
  const [loadingCompanies, setLoadingCompanies] = useState(true);
  const [loadError, setLoadError] = useState("");
  const location = useLocation();
  const navigate = useNavigate();

  const refreshCompanies = async () => {
    setLoadError("");
    try {
      setCompanies(await api<Company[]>("/api/companies"));
    } catch (error) {
      setLoadError(error instanceof Error ? error.message : "Unable to load companies.");
    } finally {
      setLoadingCompanies(false);
    }
  };

  useEffect(() => { void refreshCompanies(); }, []);

  const routeCode = location.pathname.split("/")[2] ?? "";
  const selectedCode = companies.some(company => company.companyCode === routeCode)
    ? routeCode
    : companies[0]?.companyCode ?? "";
  const selectedCompany = companies.find(company => company.companyCode === selectedCode);

  const openWorkspace = (section: string) => {
    if (selectedCode) navigate(`/${section}/${selectedCode}`);
    else navigate("/companies");
  };

  if (location.pathname.startsWith("/designer/")) {
    return <DesignerWorkspace
      companyCode={routeCode}
      companies={companies.map(company => ({ companyCode: company.companyCode, name: company.name }))}
      userName={user.userName}
      onSignOut={() => void signOut().catch(cause => setLoadError(cause instanceof Error ? cause.message : "Sign out failed."))}
    />;
  }

  return (
    <div className="min-h-screen bg-[#f6f7f9] text-slate-900">
      <aside className="fixed inset-y-0 left-0 z-20 flex w-[252px] flex-col bg-[#101a28] px-4 text-slate-300">
        <Link to="/companies" className="flex h-[76px] items-center gap-3 border-b border-white/10 px-2 text-white">
          <span className="grid size-9 place-items-center rounded-xl bg-emerald-400 text-slate-950"><Sparkles size={19} /></span>
          <span className="leading-tight"><span className="block text-[15px] font-semibold tracking-wide">Factsheet</span><span className="text-[11px] text-slate-400">STUDIO</span></span>
        </Link>

        <div className="mt-7 px-2 text-[10px] font-semibold uppercase tracking-[0.16em] text-slate-500">Workspace</div>
        <nav className="mt-2 space-y-1">
          <SideLink to="/companies" icon={<Building2 size={17} />} label="Companies" />
        </nav>

        <div className="mt-8 flex items-center justify-between px-2 text-[10px] font-semibold uppercase tracking-[0.16em] text-slate-500">
          <span>Company workspace</span><MoreHorizontal size={16} />
        </div>
        <label className="relative mt-2 block">
          <select
            value={selectedCode}
            onChange={event => navigate(`/designer/${event.target.value}`)}
            disabled={companies.length === 0}
            className="h-10 w-full appearance-none rounded-lg border border-white/10 bg-white/[0.06] px-3 pr-9 text-left text-sm text-slate-200 outline-none focus:border-white/30 disabled:opacity-50"
            aria-label="Select company workspace"
          >
            {companies.length === 0 && <option value="">No companies yet</option>}
            {companies.map(company => <option className="bg-slate-900" key={company.companyCode} value={company.companyCode}>{company.name}</option>)}
          </select>
          <ChevronDown className="pointer-events-none absolute right-3 top-3 text-slate-500" size={15} />
        </label>

        <nav className="mt-3 space-y-1">
          <WorkspaceLink onClick={() => openWorkspace("designer")} icon={<LayoutTemplate size={17} />} label="Factsheet designer" active={location.pathname.startsWith("/designer/")} disabled={!selectedCode} />
          <WorkspaceLink onClick={() => openWorkspace("data")} icon={<FileSpreadsheet size={17} />} label="Financial data" active={location.pathname.startsWith("/data/")} disabled={!selectedCode} />
          <WorkspaceLink onClick={() => openWorkspace("settings")} icon={<Settings2 size={17} />} label="Settings" active={location.pathname.startsWith("/settings/")} disabled={!selectedCode} />
        </nav>

        <div className="mt-auto border-t border-white/10 py-4">
          <button className="flex w-full items-center gap-3 rounded-lg px-2 py-2 text-left text-xs text-slate-400 hover:bg-white/5 hover:text-slate-200">
            <CircleHelp size={16} /> Help center <ArrowUpRight className="ml-auto" size={14} />
          </button>
            <div className="mt-3 flex items-center gap-3 rounded-lg bg-white/[0.05] p-3">
            <div className="grid size-8 place-items-center rounded-full bg-slate-700 text-xs font-semibold text-white">FS</div>
            <div className="min-w-0"><div className="truncate text-xs font-medium text-white">Factsheet workspace</div><div className="text-[10px] text-slate-500">Company design studio</div></div>
          </div>
        </div>
      </aside>

      <div className="min-h-screen pl-[252px]">
        <header className="flex h-[76px] items-center justify-between border-b border-slate-200/80 bg-white px-8">
          <div className="flex items-center gap-2 text-sm text-slate-400"><span>Workspace</span><span>/</span><span className="font-medium text-slate-700">{location.pathname.startsWith("/companies") ? "Companies" : selectedCompany?.name ?? "Company"}</span></div>
          <div className="flex items-center gap-4">
            <span className="hidden text-xs text-slate-600 sm:inline">{user.userName}</span>
            <Button variant="ghost" size="sm" onClick={() => void signOut().catch(error => setLoadError(error.message))}>Sign out</Button>
          </div>
        </header>
        <main className="mx-auto w-full max-w-[1440px] px-8 py-9">
          {loadError && <div role="alert" className="mb-5 rounded-lg border border-rose-200 bg-rose-50 px-4 py-3 text-sm text-rose-700">{loadError} <button className="ml-2 underline" onClick={() => void refreshCompanies()}>Retry</button></div>}
          <Routes>
            <Route path="/" element={<Navigate to="/companies" replace />} />
            <Route path="/companies" element={<CompaniesPage companies={companies} loading={loadingCompanies} onChanged={refreshCompanies} isAdmin={user.isAdmin} />} />
            <Route path="/designer/:companyCode" element={<WorkspacePage kind="designer" />} />
            <Route path="/data/:companyCode" element={<WorkspacePage kind="data" />} />
            <Route path="/settings/:companyCode" element={<WorkspacePage kind="settings" />} />
            <Route path="*" element={<Navigate to="/companies" replace />} />
          </Routes>
        </main>
      </div>
    </div>
  );
}

function SideLink({ to, icon, label }: { to: string; icon: ReactNode; label: string }) {
  return <NavLink to={to} className={({ isActive }) => `flex h-10 items-center gap-3 rounded-lg px-3 text-[13px] transition ${isActive ? "bg-white/10 font-medium text-white" : "text-slate-400 hover:bg-white/5 hover:text-slate-200"}`}>
    {icon}{label}<span className="ml-auto rounded bg-white/10 px-1.5 py-0.5 text-[10px] text-slate-400">{label === "Companies" ? "600" : ""}</span>
  </NavLink>;
}

function WorkspaceLink({ onClick, icon, label, active, disabled }: { onClick: () => void; icon: ReactNode; label: string; active: boolean; disabled: boolean }) {
  return <button onClick={onClick} disabled={disabled} className={`flex h-10 w-full items-center gap-3 rounded-lg px-3 text-left text-[13px] transition disabled:cursor-not-allowed disabled:opacity-40 ${active ? "bg-white/10 font-medium text-white" : "text-slate-400 hover:bg-white/5 hover:text-slate-200"}`}>
    {icon}{label}
  </button>;
}

function CompaniesPage({ companies, loading, onChanged, isAdmin }: { companies: Company[]; loading: boolean; onChanged: () => Promise<void>; isAdmin: boolean }) {
  const [query, setQuery] = useState("");
  const [editing, setEditing] = useState<Company | "new" | null>(null);
  const filtered = useMemo(() => companies.filter(company => `${company.name} ${company.companyCode}`.toLowerCase().includes(query.toLowerCase())), [companies, query]);

  return (
    <>
      <div className="flex flex-wrap items-end justify-between gap-4">
        <div><div className="mb-2 flex items-center gap-2 text-xs font-medium text-emerald-700"><span className="size-1.5 rounded-full bg-emerald-500" />Company portfolio</div><h1 className="text-[28px] font-semibold tracking-[-0.04em] text-slate-900">Companies</h1><p className="mt-1 text-sm text-slate-500">Manage your company workspaces and factsheet content.</p></div>
        {isAdmin && <Button onClick={() => setEditing("new")}><Plus size={16} /> Add company</Button>}
      </div>

      <div className="mt-8 grid gap-4 sm:grid-cols-3">
        <Metric label="Company workspaces" value={String(companies.length).padStart(2, "0")} icon={<Building2 size={17} />} hint="of 600 supported" />
        <Metric label="Published factsheets" value="—" icon={<LayoutTemplate size={17} />} hint="Publishing arrives in a later phase" />
        <Metric label="Financial datasets" value="—" icon={<BarChart3 size={17} />} hint="Dataset import arrives in a later phase" />
      </div>

      <Card className="mt-7 overflow-hidden">
        <div className="flex flex-wrap items-center justify-between gap-3 border-b border-slate-100 px-5 py-4">
          <div><h2 className="text-sm font-semibold text-slate-900">All companies</h2><p className="mt-0.5 text-xs text-slate-500">A workspace is created for each unique CompanyCode.</p></div>
          <label className="relative w-full sm:w-64"><Search className="absolute left-3 top-2.5 text-slate-400" size={15} /><Input value={query} onChange={event => setQuery(event.target.value)} className="h-9 pl-9 text-xs" placeholder="Search companies" aria-label="Search companies" /></label>
        </div>
        <div className="overflow-x-auto">
          <table className="w-full min-w-[740px] text-left">
            <thead className="bg-slate-50/70 text-[10px] font-semibold uppercase tracking-[0.12em] text-slate-400"><tr><th className="px-5 py-3">Company</th><th className="px-5 py-3">Company code</th><th className="px-5 py-3">Workspace</th><th className="px-5 py-3">Last updated</th><th className="px-5 py-3" /></tr></thead>
            <tbody className="divide-y divide-slate-100">
              {loading && <tr><td className="px-5 py-10 text-center text-sm text-slate-400" colSpan={5}>Loading companies…</td></tr>}
              {!loading && filtered.length === 0 && <tr><td className="px-5 py-14 text-center" colSpan={5}><div className="mx-auto mb-3 grid size-10 place-items-center rounded-xl bg-slate-100 text-slate-500"><Building2 size={18} /></div><div className="text-sm font-medium text-slate-700">{query ? "No companies match your search" : "No company workspaces available"}</div><div className="mt-1 text-xs text-slate-400">{query ? "Try another name or CompanyCode." : isAdmin ? "Create your first workspace to get started." : "Ask your administrator for access to a workspace."}</div>{!query && isAdmin && <Button variant="secondary" size="sm" className="mt-4" onClick={() => setEditing("new")}><Plus size={14} /> Add company</Button>}</td></tr>}
              {!loading && filtered.map(company => <CompanyRow key={company.companyCode} company={company} onEdit={() => setEditing(company)} onChanged={onChanged} isAdmin={isAdmin} />)}
            </tbody>
          </table>
        </div>
        <div className="flex items-center justify-between border-t border-slate-100 px-5 py-3 text-[11px] text-slate-400"><span>Showing {filtered.length} of {companies.length} companies</span><span>Maximum capacity · 600 workspaces</span></div>
      </Card>

      {editing && <CompanyDialog company={editing === "new" ? undefined : editing} onClose={() => setEditing(null)} onSaved={async () => { setEditing(null); await onChanged(); }} />}
    </>
  );
}

function Metric({ label, value, icon, hint }: { label: string; value: string; icon: ReactNode; hint: string }) {
  return <Card className="p-5"><div className="flex items-start justify-between"><div className="text-xs font-medium text-slate-500">{label}</div><span className="grid size-8 place-items-center rounded-lg bg-slate-50 text-slate-500">{icon}</span></div><div className="mt-3 text-[25px] font-semibold tracking-tight text-slate-900">{value}</div><div className="mt-1 text-[11px] text-slate-400">{hint}</div></Card>;
}

function CompanyRow({ company, onEdit, onChanged, isAdmin }: { company: Company; onEdit: () => void; onChanged: () => Promise<void>; isAdmin: boolean }) {
  const [deleting, setDeleting] = useState(false);
  const initials = company.name.split(/\s+/).slice(0, 2).map(part => part[0]).join("").toUpperCase();

  const remove = async () => {
    if (!window.confirm(`Delete ${company.name} and its workspace data? This cannot be undone.`)) return;
    setDeleting(true);
    try {
      await api<void>(`/api/companies/${encodeURIComponent(company.companyCode)}`, { method: "DELETE" });
      await onChanged();
    } catch (error) {
      window.alert(error instanceof Error ? error.message : "Unable to delete company.");
    } finally {
      setDeleting(false);
    }
  };

  return <tr className="group hover:bg-slate-50/70">
    <td className="px-5 py-3.5"><div className="flex items-center gap-3"><div className="grid size-9 place-items-center rounded-lg bg-gradient-to-br from-emerald-50 to-teal-100 text-xs font-semibold text-emerald-800">{initials}</div><div><div className="text-sm font-medium text-slate-800">{company.name}</div><div className="mt-0.5 max-w-[260px] truncate text-[11px] text-slate-400">{company.description || "No description added"}</div></div></div></td>
    <td className="px-5 py-3.5"><span className="rounded-md bg-slate-100 px-2 py-1 font-mono text-[11px] font-medium text-slate-600">{company.companyCode}</span></td>
    <td className="px-5 py-3.5"><span className="inline-flex items-center gap-1.5 text-xs text-slate-500"><span className="size-1.5 rounded-full bg-emerald-500" />Ready</span></td>
    <td className="px-5 py-3.5 text-xs text-slate-500">{new Intl.DateTimeFormat(undefined, { dateStyle: "medium" }).format(new Date(company.updatedAt))}</td>
    <td className="px-5 py-3.5"><div className="flex items-center justify-end gap-1"><Link className="rounded-md px-2.5 py-1.5 text-xs font-medium text-slate-600 hover:bg-white hover:text-slate-900" to={`/designer/${company.companyCode}`}>Open workspace <ArrowUpRight className="ml-1 inline" size={13} /></Link><Button variant="ghost" size="sm" onClick={onEdit} aria-label={`Edit ${company.name}`}>Edit</Button>{isAdmin && <Button variant="ghost" size="sm" disabled={deleting} onClick={() => void remove()} aria-label={`Delete ${company.name}`}><X size={15} /></Button>}</div></td>
  </tr>;
}

function CompanyDialog({ company, onClose, onSaved }: { company?: Company; onClose: () => void; onSaved: () => Promise<void> }) {
  const [form, setForm] = useState<CompanyInput>({ companyCode: company?.companyCode ?? "", name: company?.name ?? "", description: company?.description ?? "" });
  const [instrumentId, setInstrumentId] = useState("");
  const [resolution, setResolution] = useState<MarketResolution | null>(null);
  const [validation, setValidation] = useState<MarketValidation | null>(null);
  const [saving, setSaving] = useState(false);
  const [validating, setValidating] = useState(false);
  const [resolving, setResolving] = useState(false);
  const [error, setError] = useState("");
  const update = (key: keyof CompanyInput, value: string) => setForm(current => ({ ...current, [key]: value }));

  const resolveInstrument = async () => {
    setResolving(true);
    setError("");
    setValidation(null);
    try {
      const result = await api<MarketResolution>("/api/market/resolve", {
        method: "POST",
        body: JSON.stringify({ companyCode: form.companyCode.trim() }),
      });
      setResolution(result);
      setInstrumentId(result.instrumentId === null ? "" : String(result.instrumentId));
    } catch (cause) {
      setResolution(null);
      setInstrumentId("");
      setError(cause instanceof Error ? cause.message : "Unable to resolve an InstrumentId from company configuration.");
    } finally {
      setResolving(false);
    }
  };

  const validateInstrument = async () => {
    setValidating(true);
    setError("");
    try {
      setValidation(await api<MarketValidation>("/api/market/validate", {
        method: "POST",
        body: JSON.stringify({ companyCode: form.companyCode.trim(), instrumentId: Number(instrumentId) }),
      }));
    } catch (cause) {
      setValidation(null);
      setError(cause instanceof Error ? cause.message : "Unable to validate InstrumentId.");
    } finally {
      setValidating(false);
    }
  };

  const submit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (!company && !validation) {
      setError("Validate the CompanyCode and InstrumentId before creating the workspace.");
      return;
    }
    setSaving(true);
    setError("");
    try {
      if (company) {
        const input = { ...form, companyCode: form.companyCode.trim().toUpperCase(), name: form.name.trim(), description: form.description?.trim() || null };
        await api<Company>(`/api/companies/${encodeURIComponent(company.companyCode)}`, { method: "PUT", body: JSON.stringify(input) });
      } else {
        await api("/api/companies/onboard", {
          method: "POST",
          body: JSON.stringify({ companyCode: form.companyCode.trim(), instrumentId: Number(instrumentId), description: form.description?.trim() || null }),
        });
      }
      await onSaved();
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Unable to save company.");
    } finally {
      setSaving(false);
    }
  };

  return <div className="fixed inset-0 z-40 grid place-items-center bg-slate-950/40 p-4" role="presentation" onMouseDown={event => { if (event.target === event.currentTarget) onClose(); }}>
    <div role="dialog" aria-modal="true" aria-labelledby="company-dialog-title" className="w-full max-w-lg rounded-2xl bg-white p-6 shadow-2xl">
      <div className="flex items-start justify-between"><div><div className="mb-2 grid size-9 place-items-center rounded-xl bg-emerald-50 text-emerald-700"><Building2 size={18} /></div><h2 id="company-dialog-title" className="text-lg font-semibold tracking-tight">{company ? "Edit company" : "Add a company"}</h2><p className="mt-1 text-sm text-slate-500">{company ? "Update company workspace details." : "Validate a market instrument to create its workspace."}</p></div><Button variant="ghost" size="icon" onClick={onClose} aria-label="Close dialog"><X size={17} /></Button></div>
      <form className="mt-6 space-y-4" onSubmit={event => void submit(event)}>
        <label className="block"><span className="mb-1.5 block text-xs font-medium text-slate-700">CompanyCode <span className="text-rose-500">*</span></span><Input required minLength={1} maxLength={32} pattern="[A-Za-z0-9]+(-[A-Za-z0-9]+)*" disabled={Boolean(company)} value={form.companyCode} onChange={event => { update("companyCode", event.target.value.toUpperCase()); setResolution(null); setValidation(null); setInstrumentId(""); }} placeholder="e.g. dk-cbg" className="font-mono uppercase" /><span className="mt-1 block text-[11px] text-slate-400">1–32 letters or digits; single hyphens may separate groups.</span></label>
        {company ? <label className="block"><span className="mb-1.5 block text-xs font-medium text-slate-700">Company name <span className="text-rose-500">*</span></span><Input required maxLength={120} autoFocus value={form.name} onChange={event => update("name", event.target.value)} placeholder="Company name" /></label> : <>
          <div><Button type="button" variant="secondary" disabled={resolving || !form.companyCode.trim()} onClick={() => void resolveInstrument()}>{resolving ? "Resolving…" : "Resolve InstrumentId"}</Button>{resolution && <div role="status" className="mt-2 text-xs text-slate-600">{resolution.instrumentId !== null ? `Configuration for ${resolution.companyName ?? resolution.companyCode} resolves to InstrumentId ${resolution.instrumentId}.` : `No unique instrument was configured${resolution.availableInstrumentIds.length ? ` (candidates: ${resolution.availableInstrumentIds.join(", ")})` : ""}; enter an InstrumentId manually.`}</div>}</div>
          <label className="block"><span className="mb-1.5 block text-xs font-medium text-slate-700">InstrumentId <span className="text-rose-500">*</span></span><Input required min={1} step={1} type="number" value={instrumentId} onChange={event => { setInstrumentId(event.target.value); setValidation(null); }} className="font-mono" /><span className="mt-1 block text-[11px] text-slate-400">Resolve from Share Graph configuration or enter the provider's ID manually. It is checked against TickerUpdate before saving.</span></label>
          {validation && <div className="rounded-xl border border-emerald-200 bg-emerald-50/70 p-4"><div className="text-sm font-semibold text-emerald-950">{displayValue(validation.details.companyName)}</div><div className="mt-1 text-[11px] text-emerald-800">{validation.configurationResolverUnavailable ? "Company configuration could not be checked; the instrument ID was validated by TickerUpdate only." : validation.resolution?.requiresManualSelection ? "Configuration did not identify a unique instrument; the manually entered ID was validated by TickerUpdate." : "Instrument ID matched the company configuration and TickerUpdate."}</div><div className="mt-3 grid grid-cols-2 gap-x-4 gap-y-2 text-xs text-emerald-900"><span>InstrumentId</span><span>{validation.details.instrumentId}</span><span>Share name</span><span>{displayValue(validation.details.shareName)}</span><span>Symbol</span><span>{displayValue(validation.details.symbol)}</span><span>ISIN</span><span>{displayValue(validation.details.isin)}</span><span>Market / currency</span><span>{displayValue(validation.details.market)} / {displayValue(validation.details.currency)}</span><span>Share price</span><span>{displayValue(validation.quote.sharePrice)} {displayValue(validation.quote.currency)}</span><span>Shares outstanding</span><span>{validation.details.numberOfShares === null ? "Pending ShareDetail operation" : validation.details.numberOfShares.toLocaleString()}</span><span>Quote timestamp</span><span>{displayDate(validation.quote.dataTimestamp)}</span></div></div>}
        </>}
        <label className="block"><span className="mb-1.5 block text-xs font-medium text-slate-700">Description <span className="font-normal text-slate-400">· optional</span></span><textarea maxLength={500} value={form.description ?? ""} onChange={event => update("description", event.target.value)} placeholder="What is this company known for?" className="min-h-20 w-full resize-y rounded-lg border border-slate-200 bg-white px-3 py-2.5 text-sm outline-none placeholder:text-slate-400 focus:border-slate-400 focus:ring-2 focus:ring-slate-200" /></label>
        {error && <div role="alert" className="rounded-lg bg-rose-50 px-3 py-2 text-xs text-rose-700">{error}</div>}
        <div className="flex justify-between gap-2 border-t border-slate-100 pt-4"><Button type="button" variant="secondary" onClick={onClose}>Cancel</Button><div className="flex gap-2">{!company && <Button type="button" variant="secondary" disabled={validating || !form.companyCode.trim() || !instrumentId} onClick={() => void validateInstrument()}>{validating ? "Validating…" : validation ? "Revalidate" : "Validate market data"}</Button>}<Button type="submit" disabled={saving || (!company && !validation)}><Check size={15} />{saving ? "Saving…" : company ? "Save changes" : "Create workspace"}</Button></div></div>
      </form>
    </div>
  </div>;
}

function WorkspacePage({ kind }: { kind: "designer" | "data" | "settings" }) {
  const { companyCode = "" } = useParams();
  const [company, setCompany] = useState<Company | null>(null);
  const [error, setError] = useState("");
  useEffect(() => {
    let active = true;
    void api<Company>(`/api/companies/${encodeURIComponent(companyCode)}`).then(value => { if (active) setCompany(value); }).catch(cause => { if (active) setError(cause instanceof Error ? cause.message : "Unable to load company."); });
    return () => { active = false; };
  }, [companyCode]);

  const pages = {
    designer: { eyebrow: "FACTSHEET BUILDER", title: "Factsheet designer", icon: <LayoutTemplate size={19} />, description: "A focused canvas for building a public company factsheet." },
    data: { eyebrow: "FINANCIAL DATA", title: "Data workspace", icon: <FileSpreadsheet size={19} />, description: "Keep company financial datasets organized and ready for your factsheet." },
    settings: { eyebrow: "WORKSPACE SETTINGS", title: "Company settings", icon: <Settings2 size={19} />, description: "Manage the identity and configuration for this company workspace." },
  }[kind];

  if (error) return <div role="alert" className="rounded-xl border border-rose-200 bg-rose-50 p-5 text-sm text-rose-700">{error} <Link to="/companies" className="ml-2 underline">Back to companies</Link></div>;
  return <>
    <div className="mb-8 flex items-center gap-2 text-xs text-slate-400"><Link to="/companies" className="hover:text-slate-700">Companies</Link><span>/</span><span className="text-slate-600">{company?.name ?? companyCode}</span><span>/</span><span className="text-slate-600">{pages.title}</span></div>
    <div className="flex items-end justify-between"><div><div className="mb-2 flex items-center gap-2 text-xs font-semibold tracking-[0.12em] text-emerald-700"><span className="grid size-7 place-items-center rounded-lg bg-emerald-50">{pages.icon}</span>{pages.eyebrow}</div><h1 className="text-[28px] font-semibold tracking-[-0.04em]">{pages.title}</h1><p className="mt-1 text-sm text-slate-500">{pages.description}</p></div><span className="rounded-md bg-white px-2.5 py-1.5 font-mono text-xs text-slate-500 shadow-sm ring-1 ring-slate-200">{companyCode}</span></div>
    {kind === "designer" ? <DesignerWorkspace companyCode={companyCode} /> : kind === "data" ? <FinancialDatasetWorkspace companyCode={companyCode} /> : <Card className="mt-8"><CardHeader className="border-b border-slate-100"><CardTitle>{company?.name ?? "Loading workspace…"}</CardTitle><CardDescription>{company?.description || "Company identity and market data configuration."}</CardDescription></CardHeader><MarketDataSettingsPanel companyCode={companyCode} /></Card>}
  </>;
}

function MarketDataSettingsPanel({ companyCode }: { companyCode: string }) {
  const [settings, setSettings] = useState<MarketSettings | null>(null);
  const [instrumentId, setInstrumentId] = useState("");
  const [details, setDetails] = useState<MarketIdentity | null>(null);
  const [quote, setQuote] = useState<MarketQuote | null>(null);
  const [history, setHistory] = useState<MarketHistory | null>(null);
  const [error, setError] = useState("");
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [reload, setReload] = useState(0);

  useEffect(() => {
    let active = true;
    setLoading(true);
    setError("");
    void (async () => {
      try {
        const current = await api<MarketSettings | null>(`/api/market/${encodeURIComponent(companyCode)}/settings`);
        if (!active) return;
        setSettings(current);
        if (!current) return;
        setInstrumentId(String(current.instrumentId));
        const results = await Promise.allSettled([
          api<MarketIdentity>(`/api/market/${encodeURIComponent(companyCode)}/details`),
          api<MarketQuote>(`/api/market/${encodeURIComponent(companyCode)}/quote`),
          api<MarketHistory>(`/api/market/${encodeURIComponent(companyCode)}/history`),
        ]);
        if (!active) return;
        if (results[0].status === "fulfilled") setDetails(results[0].value);
        if (results[1].status === "fulfilled") setQuote(results[1].value);
        if (results[2].status === "fulfilled") setHistory(results[2].value);
        const errors = results.filter((result): result is PromiseRejectedResult => result.status === "rejected").map(result => result.reason instanceof Error ? result.reason.message : "Market data request failed.");
        if (errors.length) setError(errors.join(" "));
      } catch (cause) {
        if (active) setError(cause instanceof Error ? cause.message : "Unable to load market data settings.");
      } finally {
        if (active) setLoading(false);
      }
    })();
    return () => { active = false; };
  }, [companyCode, reload]);

  const saveMapping = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    setSaving(true);
    setError("");
    try {
      const saved = await api<MarketSettings>(`/api/market/${encodeURIComponent(companyCode)}/settings`, {
        method: "PUT",
        body: JSON.stringify({ companyCode, instrumentId: Number(instrumentId) }),
      });
      setSettings(saved);
      setReload(value => value + 1);
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Unable to validate and save InstrumentId.");
    } finally {
      setSaving(false);
    }
  };

  return <div className="space-y-6 p-6 md:p-8">
    <section className="rounded-xl border border-slate-200 bg-slate-50/70 p-5">
      <div className="mb-1 text-sm font-semibold text-slate-900">Market data connection</div>
      <p className="mb-4 max-w-3xl text-xs leading-5 text-slate-500">InstrumentId is stored in this company's workspace and validated with the Euroland GraphQL response before it is saved.</p>
      <form onSubmit={event => void saveMapping(event)} className="flex flex-wrap items-end gap-3">
        <label className="block w-full max-w-xs"><span className="mb-1.5 block text-xs font-medium text-slate-700">InstrumentId</span><Input type="number" min={1} step={1} required value={instrumentId} onChange={event => setInstrumentId(event.target.value)} placeholder="Enter provider ID" /></label>
        <Button type="submit" disabled={saving || !instrumentId}>{saving ? "Validating and saving…" : settings ? "Validate and update" : "Validate and save"}</Button>
        {settings && <span className="pb-2 text-[11px] text-slate-500">Last validated {displayDate(settings.validatedAt)}</span>}
      </form>
    </section>
    {error && <div role="alert" className="rounded-lg border border-rose-200 bg-rose-50 px-4 py-3 text-sm text-rose-700"><div className="font-medium">Market data request failed</div><div className="mt-1 text-xs leading-5">{error}</div></div>}
    {loading && <div className="py-8 text-center text-sm text-slate-400">Loading market data…</div>}
    {!loading && settings && <>
      <section>
        <div className="mb-3 flex items-end justify-between"><div><h2 className="text-sm font-semibold text-slate-900">Company and share details</h2><p className="mt-1 text-xs text-slate-500">InstrumentId {settings.instrumentId} · {details ? `updated ${displayDate(details.dataTimestamp)}` : "upstream timestamp unavailable"}</p></div></div>
        <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
          <InfoTile label="Company name" value={details?.companyName} />
          <InfoTile label="Share name" value={details?.shareName} />
          <InfoTile label="Symbol" value={details?.symbol} />
          <InfoTile label="ISIN" value={details?.isin} />
          <InfoTile label="Market / currency" value={`${displayValue(details?.market)} / ${displayValue(details?.currency)}`} />
          <InfoTile label="Number of shares" value={details?.numberOfShares === null || details?.numberOfShares === undefined ? "Awaiting ShareDetail source" : details.numberOfShares.toLocaleString()} />
        </div>
      </section>
      <section>
        <div className="mb-3 flex items-end justify-between"><div><h2 className="text-sm font-semibold text-slate-900">Share quote</h2><p className="mt-1 text-xs text-slate-500">Provider timestamps are shown as UTC. Values remain empty when the source omits them.</p></div></div>
        <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
          <InfoTile label="Share price" value={quote?.sharePrice} suffix={quote?.currency} />
          <InfoTile label="Previous close" value={quote?.previousClose} suffix={quote?.currency} />
          <InfoTile label="Change" value={quote?.change} suffix={quote?.currency} />
          <InfoTile label="Change %" value={quote?.changePercentage === null || quote?.changePercentage === undefined ? "—" : `${quote.changePercentage}%`} />
          <InfoTile label="Volume" value={quote?.volume} />
          <InfoTile label="Open" value={quote?.open} suffix={quote?.currency} />
          <InfoTile label="High / low" value={quote ? `${displayValue(quote.high)} / ${displayValue(quote.low)}` : "—"} suffix={quote?.currency} />
          <InfoTile label="Official close" value={quote?.officialClose} suffix={quote?.currency} />
          <InfoTile label="Quote timestamp" value={displayDate(quote?.dataTimestamp)} />
          <InfoTile label="Official close timestamp" value={displayDate(quote?.officialCloseTimestamp)} />
        </div>
      </section>
      <section>
        <div className="mb-3"><h2 className="text-sm font-semibold text-slate-900">Historical OHLCV</h2><p className="mt-1 text-xs text-slate-500">{history ? `${history.points.length} daily points · ${displayDate(history.from)} to ${displayDate(history.to)}` : "No history returned."}</p></div>
        <div className="overflow-x-auto rounded-xl border border-slate-200"><table className="w-full min-w-[640px] text-left text-xs"><thead className="bg-slate-50 text-[10px] uppercase tracking-wide text-slate-400"><tr>{["Timestamp (UTC)", "Open", "High", "Low", "Close", "Volume"].map(label => <th key={label} className="px-4 py-3 font-medium">{label}</th>)}</tr></thead><tbody className="divide-y divide-slate-100">{history?.points.slice(-20).reverse().map((point, index) => <tr key={`${point.timestamp ?? "null"}-${index}`}><td className="whitespace-nowrap px-4 py-3 text-slate-500">{displayDate(point.timestamp)}</td><td className="px-4 py-3">{displayValue(point.open)}</td><td className="px-4 py-3">{displayValue(point.high)}</td><td className="px-4 py-3">{displayValue(point.low)}</td><td className="px-4 py-3">{displayValue(point.close)}</td><td className="px-4 py-3">{displayValue(point.volume)}</td></tr>)}{(!history || history.points.length === 0) && <tr><td colSpan={6} className="px-4 py-8 text-center text-slate-400">No historical values were returned.</td></tr>}</tbody></table></div>
      </section>
    </>}
    {!loading && !settings && <div className="rounded-xl border border-dashed border-slate-300 p-8 text-center text-sm text-slate-500">Enter this company's InstrumentId to inspect market data.</div>}
  </div>;
}

function InfoTile({ label, value, suffix }: { label: string; value: string | number | null | undefined; suffix?: string | null }) {
  return <div className="rounded-xl border border-slate-200 bg-white p-4"><div className="text-[11px] font-medium text-slate-400">{label}</div><div className="mt-2 break-words text-sm font-semibold text-slate-800">{displayValue(value)}{suffix && value !== null && value !== undefined && value !== "" ? <span className="ml-1 font-normal text-slate-500">{suffix}</span> : null}</div></div>;
}

export default App;
