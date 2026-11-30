import { lazy, Suspense, useCallback, useEffect, useMemo, useRef, useState, type FormEvent } from "react";
import type * as Monaco from "monaco-editor";
import {
  ArrowLeft, ArrowUpRight, Check, ChevronDown, ChevronRight, Globe,
  Code2, ExternalLink, Eye, FileCode2, FileSpreadsheet, History, LoaderCircle, Maximize2,
  MessageSquareText, MousePointer2, PanelLeftClose, PanelLeftOpen, PanelRightClose,
  PanelRightOpen, Paperclip, RefreshCw, Save, Send, Smartphone, Sparkles,
  Layers3, Tablet, Undo2, Upload, X,
} from "lucide-react";
import { DesignReleaseWorkspace, designFiles, type DesignDocument, type DesignFile } from "./DesignReleaseWorkspace";
import { VisualInspectorPanel, type StructureNode, type VisualAction, type VisualSelection } from "./VisualInspectorPanel";

const CodeEditor = lazy(() => import("./MonacoWorkspace").then(module => ({ default: module.CodeEditor })));
const CodeDiff = lazy(() => import("./MonacoWorkspace").then(module => ({ default: module.CodeDiff })));

type ChatMessage = { id: string; role: "user" | "assistant"; content: string; createdAt: string; referenceImages: string[] };
type Checkpoint = { revision: string; createdAt: string; source: string; restoredFromRevision: string | null };
type CheckpointSnapshot = { checkpoint: Checkpoint; design: DesignDocument };
type EventItem = { id: string; kind: "status" | "tool"; text: string; failed?: boolean };
type ViewTab = "preview" | "code" | "history" | "versions";
type Viewport = "desktop" | "tablet" | "mobile";
type CompanyOption = { companyCode: string; name: string };
type AiMode = "chat" | "build";
type AiScope = "page" | "selection";
type InspectorMode = "browse" | "inspect";
const editorProtocol = "factsheet.editor.v1";

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await fetch(path, { ...init, headers: { "Content-Type": "application/json", ...init?.headers } });
  if (!response.ok) {
    const body = await response.json().catch(() => null) as { detail?: string; message?: string; errors?: Record<string, string[]> } | null;
    const errors = body?.errors ? Object.values(body.errors).flat().join(" ") : "";
    throw new Error(errors || body?.detail || body?.message || `Request failed (${response.status}).`);
  }
  if (response.status === 204) return undefined as T;
  return response.json() as Promise<T>;
}

const designUrl = (companyCode: string) => `/api/designs/${encodeURIComponent(companyCode)}`;
const emptyChat = (): ChatMessage[] => [];
const newMessage = (role: ChatMessage["role"], content: string, referenceImages: string[] = []): ChatMessage => ({
  id: crypto.randomUUID(), role, content, createdAt: new Date().toISOString(), referenceImages,
});

export function DesignerWorkspace({ companyCode, companies = [], userName = "", onSignOut }: { companyCode: string; companies?: CompanyOption[]; userName?: string; onSignOut?: () => void }) {
  return <CompanyDesigner key={companyCode} companyCode={companyCode} companies={companies} userName={userName} onSignOut={onSignOut} />;
}

function CompanyDesigner({ companyCode, companies, userName, onSignOut }: { companyCode: string; companies: CompanyOption[]; userName: string; onSignOut?: () => void }) {
  const [document, setDocument] = useState<DesignDocument | null>(null);
  const [savedDocument, setSavedDocument] = useState<DesignDocument | null>(null);
  const [messages, setMessages] = useState<ChatMessage[]>([]);
  const [checkpoints, setCheckpoints] = useState<Checkpoint[]>([]);
  const [selectedCheckpoint, setSelectedCheckpoint] = useState<CheckpointSnapshot | null>(null);
  const [selectedFile, setSelectedFile] = useState<DesignFile>("template");
  const [activeTab, setActiveTab] = useState<ViewTab>("preview");
  const [viewport, setViewport] = useState<Viewport>("desktop");
  const [prompt, setPrompt] = useState("");
  const [referenceFiles, setReferenceFiles] = useState<File[]>([]);
  const [events, setEvents] = useState<EventItem[]>([]);
  const [agentStatus, setAgentStatus] = useState("");
  const [usage, setUsage] = useState("");
  const [previewErrors, setPreviewErrors] = useState<string[]>([]);
  const [unresolvedBindings, setUnresolvedBindings] = useState<string[]>([]);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [loading, setLoading] = useState(true);
  const [agentBusy, setAgentBusy] = useState(false);
  const [busy, setBusy] = useState<"save" | "restore" | null>(null);
  const [previewRevision, setPreviewRevision] = useState(0);
  const [historyLoading, setHistoryLoading] = useState(false);
  const [structure, setStructure] = useState<StructureNode[]>([]);
  const [structureRevision, setStructureRevision] = useState("");
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [visualSelection, setVisualSelection] = useState<VisualSelection | null>(null);
  const [hoverId, setHoverId] = useState<string | null>(null);
  const [visualBusy, setVisualBusy] = useState(false);
  const [inspectorMode, setInspectorMode] = useState<InspectorMode>("inspect");
  const [aiMode, setAiMode] = useState<AiMode>("build");
  const [aiScope, setAiScope] = useState<AiScope>("page");
  const [leftOpen, setLeftOpen] = useState(true);
  const [rightOpen, setRightOpen] = useState(true);
  const [leftWidth, setLeftWidth] = useState(380);
  const [rightWidth, setRightWidth] = useState(366);
  const [diagnosticsOpen, setDiagnosticsOpen] = useState(false);
  const [activityOpen, setActivityOpen] = useState(true);
  const [changedFiles, setChangedFiles] = useState<string[]>([]);
  const [planSummary, setPlanSummary] = useState("");
  const [lastPrompt, setLastPrompt] = useState("");
  const [isFullscreen, setIsFullscreen] = useState(false);
  const previewSession = useMemo(() => crypto.randomUUID(), []);
  const agentRequest = useRef<AbortController | null>(null);
  const chatScrollRef = useRef<HTMLDivElement>(null);
  const editorRef = useRef<Monaco.editor.IStandaloneCodeEditor | null>(null);
  const previewRef = useRef<HTMLIFrameElement>(null);
  const visualEditRef = useRef<(action: VisualAction) => void>(() => undefined);

  const dirty = useMemo(() => Boolean(document && savedDocument && designFiles.some(file => document[file.key] !== savedDocument[file.key])), [document, savedDocument]);
  const currentFile = designFiles.find(file => file.key === selectedFile)!;

  const persistHistory = useCallback(async (history: ChatMessage[], targetCode = companyCode) => {
    await request(`${designUrl(targetCode)}/chat-history`, { method: "PUT", body: JSON.stringify({ messages: history.slice(-100) }) });
  }, [companyCode]);

  const reloadCheckpoints = useCallback(async (targetCode = companyCode) => {
    const result = await request<Checkpoint[]>(`${designUrl(targetCode)}/checkpoints`);
    setCheckpoints(result);
  }, [companyCode]);

  const reloadDesign = useCallback(async (targetCode = companyCode) => {
    const result = await request<{ design: DesignDocument }>(designUrl(targetCode));
    setDocument(result.design);
    setSavedDocument(result.design);
    return result;
  }, [companyCode]);

  const reloadStructure = useCallback(async () => {
    const result = await request<{ revision: string; tree: StructureNode[] }>(`${designUrl(companyCode)}/structure`);
    setStructureRevision(result.revision);
    setStructure(result.tree ?? []);
    return result;
  }, [companyCode]);

  const postPreviewCommand = useCallback((type: "select" | "scroll" | "mode", payload: Record<string, unknown>) => {
    previewRef.current?.contentWindow?.postMessage({ protocol: editorProtocol, sessionId: previewSession, type, payload }, window.location.origin);
  }, [previewSession]);

  useEffect(() => {
    let active = true;
    agentRequest.current?.abort();
    agentRequest.current = null;
    setLoading(true);
    setError(""); setNotice(""); setPrompt(""); setReferenceFiles([]); setEvents([]); setAgentStatus(""); setUsage("");
    setMessages(emptyChat()); setCheckpoints([]); setSelectedCheckpoint(null); setPreviewErrors([]); setUnresolvedBindings([]);
    setStructure([]); setStructureRevision(""); setSelectedId(null); setVisualSelection(null); setHoverId(null);
    void Promise.all([
      request<{ design: DesignDocument }>(designUrl(companyCode)),
      request<{ messages: ChatMessage[] }>(`${designUrl(companyCode)}/chat-history`),
      request<Checkpoint[]>(`${designUrl(companyCode)}/checkpoints`),
      request<{ revision: string; tree: StructureNode[] }>(`${designUrl(companyCode)}/structure`),
    ]).then(([result, history, versions, outline]) => {
      if (!active) return;
      setDocument(result.design); setSavedDocument(result.design);
      setMessages(history.messages ?? []); setCheckpoints(versions);
      setStructure(outline.tree ?? []); setStructureRevision(outline.revision);
    }).catch(cause => {
      if (active) setError(cause instanceof Error ? cause.message : "Unable to load this company's designer workspace.");
    }).finally(() => { if (active) setLoading(false); });
    return () => { active = false; agentRequest.current?.abort(); agentRequest.current = null; };
  }, [companyCode]);

  useEffect(() => {
    const onMessage = (event: MessageEvent) => {
      if (event.origin !== window.location.origin || event.source !== previewRef.current?.contentWindow) return;
      const data = event.data as { protocol?: unknown; sessionId?: unknown; type?: unknown; payload?: unknown } | null;
      if (!data || data.protocol !== editorProtocol || data.sessionId !== previewSession || typeof data.type !== "string" || !data.payload || typeof data.payload !== "object" || Array.isArray(data.payload)) return;
      const payload = data.payload as Record<string, unknown>;
      const nodeId = (value: unknown) => typeof value === "string" && /^[A-Za-z][A-Za-z0-9_-]{0,63}$/.test(value);
      if (!("ready|hover|select|action|edit-ai").split("|").includes(data.type)) return;
      if (data.type === "ready" && (typeof payload.revision !== "string" || !/^[0-9a-f]{64}$/i.test(payload.revision))) return;
      if (data.type === "hover" && payload.elementId !== null && !nodeId(payload.elementId)) return;
      if (data.type === "select" && (!nodeId(payload.elementId) || typeof payload.name !== "string" || payload.name.length > 80
        || !["chart", "table", "section", "text", "image", "block"].includes(String(payload.type))
        || (payload.binding !== null && typeof payload.binding !== "string")
        || (payload.text !== null && (typeof payload.text !== "string" || payload.text.length > 500))
        || !payload.styles || typeof payload.styles !== "object" || Array.isArray(payload.styles)
        || (payload.chart !== null && (typeof payload.chart !== "object" || Array.isArray(payload.chart))))) return;
      if (data.type === "action" && (!nodeId(payload.elementId) || !["duplicate", "move-up", "move-down", "delete"].includes(String(payload.action)))) return;
      if (data.type === "edit-ai" && !nodeId(payload.elementId)) return;
      if (data.type === "ready") {
        postPreviewCommand("mode", { mode: inspectorMode });
        if (selectedId) postPreviewCommand("select", { elementId: selectedId });
      } else if (data.type === "hover") {
        setHoverId(typeof payload.elementId === "string" ? payload.elementId : null);
      } else if (data.type === "select" && typeof payload.elementId === "string") {
        setSelectedId(payload.elementId);
        setVisualSelection({
          elementId: payload.elementId,
          name: typeof payload.name === "string" ? payload.name : undefined,
          type: typeof payload.type === "string" ? payload.type : undefined,
          binding: typeof payload.binding === "string" ? payload.binding : null,
          text: typeof payload.text === "string" ? payload.text : undefined,
          styles: payload.styles && typeof payload.styles === "object" && !Array.isArray(payload.styles) ? payload.styles as Record<string, string> : undefined,
          chart: payload.chart && typeof payload.chart === "object" && !Array.isArray(payload.chart) ? payload.chart as VisualSelection["chart"] : null,
        });
      } else if (data.type === "action" && typeof payload.elementId === "string" && payload.elementId === selectedId
        && ["duplicate", "move-up", "move-down", "delete"].includes(String(payload.action))) {
        if (payload.action === "delete" && !window.confirm("Delete the selected element from this design?")) return;
        visualEditRef.current({ elementId: payload.elementId, action: payload.action as VisualAction["action"] });
      } else if (data.type === "edit-ai" && typeof payload.elementId === "string" && payload.elementId === selectedId) {
        setAiMode("build"); setAiScope("selection"); setRightOpen(true);
      }
    };
    window.addEventListener("message", onMessage);
    return () => window.removeEventListener("message", onMessage);
  }, [previewSession, postPreviewCommand, inspectorMode, selectedId]);

  useEffect(() => {
    postPreviewCommand("mode", { mode: inspectorMode });
  }, [inspectorMode, postPreviewCommand]);

  useEffect(() => {
    const onFullscreen = () => setIsFullscreen(Boolean(window.document.fullscreenElement));
    window.document.addEventListener("fullscreenchange", onFullscreen);
    return () => window.document.removeEventListener("fullscreenchange", onFullscreen);
  }, []);

  useEffect(() => {
    const container = chatScrollRef.current;
    if (container) container.scrollTop = container.scrollHeight;
  }, [messages, events, agentStatus]);

  const refreshPreview = () => {
    setPreviewErrors([]); setUnresolvedBindings([]); setPreviewRevision(value => value + 1);
    void reloadStructure().catch(cause => setError(cause instanceof Error ? cause.message : "Unable to refresh section tree."));
  };

  const selectElement = (elementId: string) => {
    setSelectedId(elementId);
    setActiveTab("preview");
    postPreviewCommand("select", { elementId });
    postPreviewCommand("scroll", { elementId });
  };

  const visualEdit = async (action: VisualAction) => {
    if (visualBusy) return;
    if (dirty) { setError("Save source changes before using the visual inspector."); return; }
    if (!structureRevision) { setError("The section tree is not ready. Refresh the preview and try again."); return; }
    setVisualBusy(true); setError(""); setNotice("");
    try {
      const result = await request<{ revision: string; design: DesignDocument; tree: StructureNode[] }>(`${designUrl(companyCode)}/visual-edit`, { method: "POST", body: JSON.stringify({ expectedRevision: structureRevision, ...action }) });
      setStructureRevision(result.revision); setStructure(result.tree ?? []);
      setDocument(result.design); setSavedDocument(result.design);
      if (action.action === "delete") { setSelectedId(null); setVisualSelection(null); }
      setNotice("Visual change saved to the design draft.");
      refreshPreview();
      await reloadCheckpoints();
    } catch (cause) {
      const message = cause instanceof Error ? cause.message : "Visual edit failed.";
      setError(message);
      if (/stale|revision|conflict/i.test(message)) void reloadStructure();
    } finally { setVisualBusy(false); }
  };
  visualEditRef.current = visualEdit;

  const startResize = (side: "left" | "right", event: React.PointerEvent<HTMLDivElement>) => {
    event.preventDefault();
    const startX = event.clientX;
    const startWidth = side === "left" ? leftWidth : rightWidth;
    const onMove = (move: PointerEvent) => {
      const delta = move.clientX - startX;
      const max = Math.min(480, Math.max(230, window.innerWidth - 460));
      const width = Math.min(max, Math.max(230, startWidth + (side === "left" ? delta : -delta)));
      if (side === "left") setLeftWidth(width); else setRightWidth(width);
    };
    const onUp = () => { window.removeEventListener("pointermove", onMove); window.removeEventListener("pointerup", onUp); };
    window.addEventListener("pointermove", onMove);
    window.addEventListener("pointerup", onUp, { once: true });
  };

  const save = async () => {
    if (!document || busy) return;
    setBusy("save"); setError(""); setNotice("");
    try {
      await request<void>(designUrl(companyCode), { method: "PUT", body: JSON.stringify(document) });
      setSavedDocument(document);
      await reloadCheckpoints();
      refreshPreview();
      setNotice("Draft saved. Review the preview before publishing.");
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Unable to save this draft.");
    } finally { setBusy(null); }
  };

  const runAgent = async (event?: FormEvent) => {
    event?.preventDefault();
    const message = prompt.trim();
    if (!message || agentBusy) return;
    setError(""); setNotice(""); setUsage(""); setEvents([]); setChangedFiles([]); setPlanSummary(""); setLastPrompt(message); setAgentStatus("Preparing company design context…");
    setAgentBusy(true);
    const controller = new AbortController(); agentRequest.current = controller;
    const pendingUser = newMessage("user", message, referenceFiles.map(file => file.name));
    const pendingAssistant = newMessage("assistant", "");
    const historyForRequest = [...messages, pendingUser, pendingAssistant].slice(-100);
    const nextConversation = historyForRequest.slice(0, -2).filter(item => item.content.trim()).slice(-12).map(item => ({ role: item.role, content: item.content }));
    let assistantText = "";
    setMessages(historyForRequest);
    try {
      await persistHistory(historyForRequest);
      const images = await Promise.all(referenceFiles.map(async file => ({ name: file.name, dataUrl: await readAsDataUrl(file) })));
      const response = await fetch(`/api/ai/design/${encodeURIComponent(companyCode)}/stream`, {
        method: "POST", headers: { "Content-Type": "application/json", Accept: "text/event-stream" }, signal: controller.signal,
        body: JSON.stringify({ message, conversation: nextConversation, images, mode: aiMode, selection: aiScope === "selection" && selectedId ? { elementId: selectedId, expectedRevision: structureRevision } : undefined }),
      });
      if (!response.ok || !response.body) {
        const body = await response.json().catch(() => null) as { detail?: string; message?: string } | null;
        throw new Error(body?.detail || body?.message || `AI request failed (${response.status}).`);
      }
      setPrompt(""); setReferenceFiles([]);
      const reader = response.body.getReader(); const decoder = new TextDecoder(); let buffer = "";
      const handleFrame = (frame: string) => {
        let eventType = "message"; const dataLines: string[] = [];
        for (const line of frame.split(/\r?\n/)) {
          if (line.startsWith("event:")) eventType = line.slice(6).trim();
          else if (line.startsWith("data:")) dataLines.push(line.slice(5).trim());
        }
        if (!dataLines.length) return;
        let payload: Record<string, unknown>;
        try { payload = JSON.parse(dataLines.join("\n")) as Record<string, unknown>; } catch { return; }
        if (eventType === "text") {
          const fragment = String(payload.text || ""); assistantText += fragment;
          setMessages(current => current.map(item => item.id === pendingAssistant.id ? { ...item, content: item.content + fragment } : item));
        } else if (eventType === "status") setAgentStatus(String(payload.message || "Working…"));
        else if (eventType === "plan") {
          const summary = String(payload.summary || payload.message || "Plan ready");
          setPlanSummary(summary);
          setEvents(current => [...current, { id: crypto.randomUUID(), kind: "status" as const, text: summary }].slice(-20));
        }
        else if (eventType === "tool_start") {
          const name = String(payload.name || "design tool");
          setEvents(current => [...current, { id: crypto.randomUUID(), kind: "tool" as const, text: `Running ${name}…` }].slice(-20));
        } else if (eventType === "tool_result") {
          const result = payload.result as { ok?: boolean; errors?: string[]; error?: string } | undefined;
          const failed = result?.ok === false;
          const detail = failed ? result?.errors?.[0] || result?.error || "needs attention" : "complete";
          const name = String(payload.name || "Design tool");
          setEvents(current => [...current, { id: crypto.randomUUID(), kind: "tool" as const, text: `${name}: ${detail}`, failed }].slice(-20));
        } else if (eventType === "file_changed" || eventType === "file") {
          const name = String(payload.file || payload.filename || payload.name || "design file");
          setChangedFiles(current => current.includes(name) ? current : [...current, name]);
          setEvents(current => [...current, { id: crypto.randomUUID(), kind: "status" as const, text: `Changed ${name}` }].slice(-20));
        } else if (eventType === "validation" || eventType === "preview") {
          setEvents(current => [...current, { id: crypto.randomUUID(), kind: "status" as const, text: String(payload.message || (eventType === "validation" ? "Design validated" : "Preview ready")), failed: payload.ok === false }].slice(-20));
        } else if (eventType === "usage") {
          const value = payload as { totalTokens?: number }; setUsage(`${value.totalTokens ?? 0} tokens used`);
        } else if (eventType === "complete") {
          setAgentStatus(String(payload.message || "Design session complete."));
          const saved = payload.savedDraft === true;
          setNotice(saved ? "AI generated and saved a validated draft. Review the preview before publishing." : aiMode === "chat" ? "Chat complete. No design files were changed." : "The AI session ended without saving a validated design.");
          if (saved) {
            void Promise.all([reloadDesign(), reloadCheckpoints()]).then(refreshPreview).catch(cause => setError(cause instanceof Error ? cause.message : "Draft was saved, but the workspace did not refresh."));
          }
        } else if (eventType === "error") {
          setError(String(payload.message || "The design agent failed.")); setAgentStatus("");
        } else if (eventType === "cancelled") {
          setAgentStatus("Run cancelled.");
        }
      };
      while (true) {
        const { value, done } = await reader.read();
        buffer += decoder.decode(value, { stream: !done });
        const frames = buffer.split(/\r?\n\r?\n/); buffer = frames.pop() || "";
        for (const frame of frames) handleFrame(frame);
        if (done) break;
      }
      if (buffer.trim()) handleFrame(buffer);
    } catch (cause) {
      if (controller.signal.aborted) {
        assistantText = assistantText || "Generation cancelled.";
        setAgentStatus("Generation cancelled.");
      } else {
        const messageText = cause instanceof Error ? cause.message : "Unable to reach the design agent.";
        assistantText = assistantText || messageText;
        setError(messageText); setAgentStatus("");
      }
    } finally {
      const finished = [...historyForRequest.slice(0, -1), { ...pendingAssistant, content: assistantText || "The session ended without a response." }].slice(-100);
      setMessages(finished);
      try { await persistHistory(finished); } catch (cause) { setError(cause instanceof Error ? `Chat could not be saved: ${cause.message}` : "Chat history could not be saved."); }
      if (agentRequest.current === controller) agentRequest.current = null;
      setAgentBusy(false);
    }
  };

  const cancelAgent = () => agentRequest.current?.abort();

  const restore = async (revision: string) => {
    setBusy("restore"); setError(""); setNotice("");
    try {
      await request(`${designUrl(companyCode)}/checkpoints/${encodeURIComponent(revision)}/restore`, { method: "POST" });
      await reloadDesign(); await reloadCheckpoints(); refreshPreview();
      setNotice(`Restored checkpoint ${revision}. A new checkpoint records this restore.`);
    } catch (cause) { setError(cause instanceof Error ? cause.message : "Unable to restore this checkpoint."); }
    finally { setBusy(null); }
  };

  const selectCheckpoint = async (checkpoint: Checkpoint) => {
    setHistoryLoading(true); setError("");
    try { setSelectedCheckpoint(await request<CheckpointSnapshot>(`${designUrl(companyCode)}/checkpoints/${encodeURIComponent(checkpoint.revision)}`)); }
    catch (cause) { setError(cause instanceof Error ? cause.message : "Unable to load checkpoint contents."); }
    finally { setHistoryLoading(false); }
  };

  const inspectPreview = () => {
    const frame = previewRef.current;
    if (!frame) return;
    try {
      const doc = frame.contentDocument;
      if (!doc) return;
      const dataNode = doc.getElementById("factsheet-runtime-data");
      if (!dataNode && doc.body?.textContent?.trim()) {
        const bodyText = doc.body.textContent.trim();
        setPreviewErrors([bodyText.length <= 700 ? bodyText : "The preview endpoint returned an error response."]);
        setUnresolvedBindings([]);
        return;
      }
      if (dataNode?.textContent) {
        const data = JSON.parse(dataNode.textContent) as { sources?: Record<string, { available?: boolean; error?: string; datasets?: Record<string, { available?: boolean }> }> };
        const unavailable: string[] = [];
        for (const [name, value] of Object.entries(data.sources ?? {})) {
          if (value?.available === false) unavailable.push(`${name}: ${value.error || "data source unavailable"}`);
          for (const [datasetCode, dataset] of Object.entries(value?.datasets ?? {})) if (dataset?.available === false) unavailable.push(`Dataset ${datasetCode}: not published`);
        }
        const chartWarnings = Array.from(doc.querySelectorAll("[data-chart]"))
          .filter(element => element.textContent?.includes("Chart runtime unavailable"))
          .map(() => "The approved self-hosted Highcharts asset is not installed; chart placeholders remain visible.");
        setPreviewErrors([...unavailable, ...chartWarnings]);
      }
      const aliases = JSON.parse(document?.bindings ?? "{}").sources as Array<{ alias?: string }> | undefined;
      const allowed = new Set((aliases ?? []).map(source => source.alias).filter(Boolean));
      const localVariables = new Set([...(document?.template.matchAll(/\bfor\s+([A-Za-z_]\w*)\s+in\b/g) ?? [])].map(match => match[1]));
      const reserved = new Set(["if", "unless", "for", "else", "end", "empty", "wrap", "while", "case", "when", "func", "ret", "break", "continue", "include", "import", "capture", "with", "tablerow"]);
      const roots = [...(document?.template.matchAll(/\{\{\s*([A-Za-z_]\w*)\s*\./g) ?? [])].map(match => match[1]);
      setUnresolvedBindings([...new Set(roots.filter(root => !allowed.has(root) && !localVariables.has(root) && !reserved.has(root)))].sort());
    } catch (cause) {
      setPreviewErrors([cause instanceof Error ? `Preview diagnostics could not be read: ${cause.message}` : "Preview diagnostics could not be read."]);
    }
  };

  const onEditorMount = (editor: Monaco.editor.IStandaloneCodeEditor) => { editorRef.current = editor; };
  const undo = () => { editorRef.current?.trigger("factsheet-toolbar", "undo", null); };
  const onFileChange = (value?: string) => setDocument(current => current ? { ...current, [selectedFile]: value ?? "" } : current);

  if (loading) return <div className="fs-designer-loading"><LoaderCircle className="mr-2 animate-spin" size={16} />Loading company design and conversation…</div>;
  if (!document) return <div role="alert" className="fs-designer-loading text-rose-700">{error || "The design workspace is unavailable."}</div>;

  return <section className="fs-designer" aria-label="Factsheet designer">
    <header className="fs-designer-toolbar">
      <div className="fs-toolbar-start">
        <a href="/companies" className="fs-icon-button" title="Back to companies" aria-label="Back to companies"><ArrowLeft size={16}/></a>
        <div className="fs-brand-mark"><Sparkles size={17}/></div>
        <span className="fs-brand-name">Factsheet <strong>Studio</strong></span>
        <span className="fs-toolbar-divider" />
        <select aria-label="Select company workspace" value={companyCode} onChange={event => { window.location.href = `/designer/${encodeURIComponent(event.target.value)}`; }} className="fs-company-select">
          {!companies.some(company => company.companyCode === companyCode) && <option value={companyCode}>{companyCode}</option>}
          {companies.map(company => <option key={company.companyCode} value={company.companyCode}>{company.name} · {company.companyCode}</option>)}
        </select>
      </div>
      <div className="fs-toolbar-end">
        <span className={`fs-save-state ${dirty ? "is-dirty" : ""}`}><span className="fs-state-dot"/>{dirty ? "Unsaved" : "Draft saved"}</span>
        <a href={`/data/${encodeURIComponent(companyCode)}`} className="fs-toolbar-link" title="Excel Data"><FileSpreadsheet size={15}/><span>Excel Data</span></a>
        <a href={`/site-widget/${encodeURIComponent(companyCode)}`} className="fs-toolbar-link" title="Site Widget"><Globe size={15}/><span>Site Widget</span></a>
        <button type="button" className="fs-toolbar-link" onClick={() => { setActiveTab("preview"); setLeftOpen(value => !value); }} title={leftOpen ? "Hide inspector" : "Show inspector"}>{leftOpen ? <PanelLeftClose size={16}/> : <PanelLeftOpen size={16}/>}</button>
        <button type="button" className="fs-toolbar-link" onClick={() => setRightOpen(value => !value)} title={rightOpen ? "Hide AI chat" : "Show AI chat"}>{rightOpen ? <PanelRightClose size={16}/> : <PanelRightOpen size={16}/>}</button>
        <button type="button" className="fs-toolbar-link" onClick={() => { if (window.document.fullscreenElement) void window.document.exitFullscreen(); else void window.document.documentElement.requestFullscreen(); }} title={isFullscreen ? "Exit fullscreen" : "Fullscreen"}><Maximize2 size={15}/></button>
        <span className="fs-toolbar-divider"/>
        <button type="button" onClick={() => void save()} disabled={busy !== null || !dirty} className="fs-toolbar-save"><Save size={14}/><span>{busy === "save" ? "Saving…" : "Save"}</span></button>
        <button type="button" onClick={() => setActiveTab("versions")} className="fs-toolbar-publish"><Upload size={14}/><span>Publish</span></button>
        {onSignOut && <button type="button" className="fs-user-button" title={`Sign out ${userName}`} onClick={onSignOut}>{userName?.slice(0, 1).toUpperCase() || "U"}</button>}
      </div>
    </header>

    {(error || notice) && <div className={`fs-notice ${error ? "is-error" : ""}`} role={error ? "alert" : "status"}><span>{error || notice}</span><button type="button" onClick={() => { setError(""); setNotice(""); }} aria-label="Dismiss message"><X size={14}/></button></div>}

    <div className="fs-workspace-grid" style={{ gridTemplateColumns: `${leftOpen ? `${leftWidth}px 5px` : "0px 0px"} minmax(0,1fr) ${rightOpen ? `5px ${rightWidth}px` : "0px 0px"}` }}>
      <aside className={`fs-inspector-pane ${leftOpen ? "" : "is-collapsed"}`}><VisualInspectorPanel tree={structure} selectedId={selectedId} selection={visualSelection} hoverId={hoverId} busy={visualBusy} onSelect={selectElement} onEdit={action => void visualEdit(action)} onEditWithAi={() => { setAiMode("build"); setAiScope("selection"); setRightOpen(true); }} /></aside>
      <div role="separator" aria-orientation="vertical" aria-label="Resize inspector panel" className={`fs-resize-handle ${leftOpen ? "" : "is-collapsed"}`} onPointerDown={event => startResize("left", event)} />
      <aside className={`fs-chat-pane ${rightOpen ? "" : "is-collapsed"}`}>
        <div className="fs-chat-header"><div><MessageSquareText size={17}/><strong>AI Assistant</strong><span>{messages.length ? `${Math.ceil(messages.length / 2)} turns` : "Ready"}</span></div><button type="button" onClick={() => setRightOpen(false)} title="Collapse AI chat"><PanelRightClose size={16}/></button></div>
        <div ref={chatScrollRef} className="fs-chat-messages" aria-live="polite">
          {messages.length === 0 && <div className="fs-chat-empty"><div className="fs-chat-empty-icon"><Sparkles size={20}/></div><strong>What would you like to create?</strong><p>Describe a layout, attach a screenshot, or select an element in the preview and ask for a change.</p><button type="button" onClick={() => setPrompt("Create a clear investor factsheet with a quote header, key figures and annual performance charts.")}>Start with a layout idea <ArrowUpRight size={13}/></button></div>}
          {messages.map(message => <div key={message.id} className={`max-w-[96%] rounded-xl px-3 py-2.5 ${message.role === "user" ? "ml-auto bg-slate-900 text-white" : "border border-slate-200 bg-white text-slate-700"}`}>
            <div className={`mb-1 text-[9px] font-semibold uppercase tracking-[.12em] ${message.role === "user" ? "text-slate-300" : "text-emerald-700"}`}>{message.role === "user" ? "You" : "Factsheet AI"}<span className="ml-2 font-normal normal-case tracking-normal opacity-60">{new Date(message.createdAt).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" })}</span></div>
            <div className="whitespace-pre-wrap break-words text-xs leading-5">{message.content || (agentBusy && message.id === messages.at(-1)?.id ? "Thinking…" : "")}</div>
            {message.referenceImages.length > 0 && <div className="mt-2 flex flex-wrap gap-1">{message.referenceImages.map((name, index) => <span key={`${name}-${index}`} className="max-w-40 truncate rounded bg-black/5 px-2 py-1 text-[9px]" title={name}>Image · {name}</span>)}</div>}
          </div>)}
          {(agentStatus || events.length > 0) && <div className="fs-agent-activity">
            <button type="button" className="fs-activity-toggle" onClick={() => setActivityOpen(value => !value)}><span>{agentBusy && <LoaderCircle size={13} className="animate-spin"/>}{agentStatus || "Recent activity"}</span>{activityOpen ? <ChevronDown size={13}/> : <ChevronRight size={13}/>}</button>
            {activityOpen && <div className="fs-activity-list">{planSummary && <div className="fs-activity-plan">Plan · {planSummary}</div>}{events.map(item => <div key={item.id} className={item.failed ? "is-failed" : ""}><Check size={11}/>{item.text}</div>)}{changedFiles.length > 0 && <button type="button" className="fs-activity-files" onClick={() => { setSelectedFile(designFiles.find(file => changedFiles.some(name => name.includes(file.filename)))?.key ?? "template"); setActiveTab("code"); }}>View changed files · {changedFiles.join(", ")} <Code2 size={11}/></button>}{usage && <small>{usage}</small>}</div>}
          </div>}
        </div>
        <form onSubmit={event => void runAgent(event)} className="fs-chat-composer">
          <div className="fs-chat-mode"><button type="button" className={aiMode === "chat" ? "is-active" : ""} onClick={() => setAiMode("chat")}>Chat</button><button type="button" className={aiMode === "build" ? "is-active" : ""} onClick={() => setAiMode("build")}>Build</button><span>{aiMode === "chat" ? "Discuss only" : "Edits draft files"}</span></div>
          {selectedId && aiScope === "selection" && <div className="fs-selection-chip"><MousePointer2 size={12}/><span className="truncate">{visualSelection?.name || structure.flatMap(node => [node, ...(node.children ?? [])]).find(node => node.id === selectedId)?.name || selectedId}</span><button type="button" onClick={() => setAiScope("page")} title="Remove selected element context"><X size={12}/></button></div>}
          {selectedId && aiScope === "page" && <button type="button" className="fs-use-selection" onClick={() => setAiScope("selection")}><MousePointer2 size={12}/>Use selected element as context</button>}
          <textarea value={prompt} onChange={event => setPrompt(event.target.value)} onKeyDown={event => { if (event.key === "Enter" && !event.shiftKey) { event.preventDefault(); void runAgent(); } }} placeholder={aiMode === "chat" ? "Ask about this factsheet…" : "Describe what to build or change…"} maxLength={4000} rows={3} className="fs-chat-textarea" aria-label="Design request" />
          <div className="fs-composer-actions">
            <div className="flex min-w-0 flex-wrap items-center gap-1.5">
              <label className="inline-flex h-8 cursor-pointer items-center gap-1.5 rounded-lg border border-slate-200 px-2.5 text-[10px] text-slate-600 hover:bg-slate-50"><Paperclip size={12} />Screenshot<input type="file" accept="image/png,image/jpeg,image/webp" multiple className="sr-only" onChange={event => { const chosen = Array.from(event.target.files || []); const allowed = chosen.filter(file => file.size <= 1_500_000 && ["image/png", "image/jpeg", "image/webp"].includes(file.type)); setReferenceFiles(current => [...current, ...allowed].slice(0, 3)); if (chosen.some(file => file.size > 1_500_000)) setError("Each reference image must be 1.5 MB or smaller."); event.currentTarget.value = ""; }} /></label>
              {referenceFiles.map((file, index) => <button type="button" key={`${file.name}-${index}`} onClick={() => setReferenceFiles(current => current.filter((_, itemIndex) => itemIndex !== index))} title="Remove screenshot" className="inline-flex max-w-32 items-center gap-1 truncate rounded-md bg-slate-100 px-2 py-1.5 text-[9px] text-slate-600">{file.name}<X size={10} /></button>)}
            </div>
            {agentBusy ? <button type="button" onClick={cancelAgent} className="fs-cancel-button"><X size={13} />Cancel</button> : <button type="submit" disabled={!prompt.trim()} className="fs-send-button"><Send size={13} />{aiMode === "chat" ? "Ask" : "Build"}</button>}
          </div>
          {lastPrompt && !agentBusy && <button type="button" className="fs-retry-button" onClick={() => setPrompt(lastPrompt)}>Retry last prompt</button>}
        </form>
      </aside>

      <section className="fs-canvas-pane flex min-h-0 min-w-0 flex-col bg-white">
        <div className="flex flex-wrap items-center justify-between gap-2 border-b border-slate-200 px-3 py-2.5 md:px-4">
          <div className="flex items-center gap-1" role="tablist" aria-label="Designer workspace">
            <TabButton active={activeTab === "preview"} onClick={() => setActiveTab("preview")} icon={<Eye size={13} />} label="Preview" />
            <TabButton active={activeTab === "code"} onClick={() => setActiveTab("code")} icon={<Code2 size={13} />} label="Code" />
            <TabButton active={activeTab === "history"} onClick={() => { setActiveTab("history"); void reloadCheckpoints(); }} icon={<History size={13} />} label="History" />
            <TabButton active={activeTab === "versions"} onClick={() => setActiveTab("versions")} icon={<Layers3 size={13} />} label="Versions" />
          </div>
          {activeTab === "preview" && <div className="flex items-center gap-1.5">
            <ViewportButton selected={viewport === "desktop"} title="Desktop" onClick={() => setViewport("desktop")} icon={<Maximize2 size={13} />} />
            <ViewportButton selected={viewport === "tablet"} title="Tablet" onClick={() => setViewport("tablet")} icon={<Tablet size={13} />} />
            <ViewportButton selected={viewport === "mobile"} title="Mobile" onClick={() => setViewport("mobile")} icon={<Smartphone size={13} />} />
            <button type="button" title="Refresh live draft preview" onClick={refreshPreview} className="grid size-8 place-items-center rounded-lg border border-slate-200 text-slate-600 hover:bg-slate-50"><RefreshCw size={13} /></button>
          </div>}
          {activeTab === "code" && <div className="flex items-center gap-1.5"><button type="button" title="Undo editor change" onClick={undo} className="grid size-8 place-items-center rounded-lg border border-slate-200 text-slate-600 hover:bg-slate-50"><Undo2 size={13} /></button><button type="button" onClick={() => void save()} disabled={busy !== null || !dirty} className="inline-flex h-8 items-center gap-1.5 rounded-lg bg-emerald-700 px-2.5 text-[10px] font-medium text-white hover:bg-emerald-800 disabled:opacity-50"><Save size={12} />Save draft</button></div>}
        </div>

        {activeTab === "preview" && <div className="flex min-h-0 flex-1 flex-col">
          {(previewErrors.length > 0 || unresolvedBindings.length > 0 || dirty) && <div className="flex min-h-8 items-center justify-between gap-3 border-b border-slate-200 bg-white px-3 py-1.5 text-[10px] text-slate-600">
            <span>{dirty ? "Unsaved source edits" : `${previewErrors.length + unresolvedBindings.length} preview diagnostics`}</span>
            <button type="button" aria-expanded={diagnosticsOpen} onClick={() => setDiagnosticsOpen(value => !value)} className="inline-flex items-center gap-1 rounded px-2 py-1 hover:bg-slate-100">Diagnostics <ChevronDown size={12} className={diagnosticsOpen ? "rotate-180" : ""}/></button>
          </div>}
          {diagnosticsOpen && <div className="max-h-32 space-y-1 overflow-auto border-b border-slate-200 bg-slate-50 px-3 py-2 text-[10px] leading-4 text-amber-900">
            {dirty && <div>Save code changes before refreshing the rendered draft.</div>}
            {previewErrors.map(item => <div key={item}>Data unavailable · {item}</div>)}
            {unresolvedBindings.length > 0 && <div>Unresolved template aliases · {unresolvedBindings.join(", ")}. Add a registered source in bindings.json or correct the template.</div>}
          </div>}
          <div className="flex min-h-[560px] flex-1 justify-center overflow-auto bg-[#e9edf1] p-3 md:p-5">
            <div className={`flex min-h-[560px] shrink-0 flex-col overflow-hidden border border-slate-300 bg-white shadow-lg transition-[width] duration-200 ${viewport === "desktop" ? "w-full" : viewport === "tablet" ? "w-[770px] max-w-none" : "w-[392px] max-w-none"}`}>
              <div className="flex h-8 shrink-0 items-center gap-1.5 border-b border-slate-200 bg-slate-50 px-2"><span className="size-1.5 rounded-full bg-rose-300"/><span className="size-1.5 rounded-full bg-amber-300"/><span className="size-1.5 rounded-full bg-emerald-300"/><span className="ml-1 min-w-0 flex-1 truncate rounded bg-white px-2 py-1 text-[9px] text-slate-400">/preview/{companyCode}</span><div className="flex gap-0.5 rounded-md border border-slate-200 bg-white p-0.5"><button type="button" aria-label="Browse preview" title="Browse preview" aria-pressed={inspectorMode === "browse"} onClick={() => setInspectorMode("browse")} className={`grid size-6 place-items-center rounded ${inspectorMode === "browse" ? "bg-slate-800 text-white" : "text-slate-500 hover:bg-slate-100"}`}><Eye size={12}/></button><button type="button" aria-label="Inspect elements" title="Inspect elements" aria-pressed={inspectorMode === "inspect"} onClick={() => setInspectorMode("inspect")} className={`grid size-6 place-items-center rounded ${inspectorMode === "inspect" ? "bg-cyan-800 text-white" : "text-slate-500 hover:bg-slate-100"}`}><MousePointer2 size={12}/></button></div><a href={`/preview/${encodeURIComponent(companyCode)}`} target="_blank" rel="noreferrer" aria-label="Open draft preview in new tab" title="Open draft preview" className="grid size-6 place-items-center rounded text-slate-500 hover:bg-slate-200"><ExternalLink size={12}/></a></div>
              <iframe key={`${companyCode}-${previewRevision}`} ref={previewRef} title={`${companyCode} live factsheet preview`} src={`/preview/${encodeURIComponent(companyCode)}?editorSession=${encodeURIComponent(previewSession)}&refresh=${previewRevision}`} onLoad={inspectPreview} className="min-h-[530px] w-full flex-1 border-0 bg-white" />
            </div>
          </div>
        </div>}

        {activeTab === "code" && <div className="flex min-h-[600px] flex-1 flex-col">
          <div className="flex items-center justify-between border-b border-slate-200 bg-slate-50/80 px-3 py-2"><div className="flex min-w-0 items-center gap-1 overflow-x-auto" role="tablist" aria-label="Design source files">{designFiles.map(file => <button type="button" role="tab" aria-selected={selectedFile === file.key} key={file.key} onClick={() => setSelectedFile(file.key)} className={`inline-flex shrink-0 items-center gap-1.5 rounded-md px-2.5 py-1.5 text-[10px] ${selectedFile === file.key ? "bg-white font-semibold text-slate-800 shadow-sm" : "text-slate-500 hover:bg-white/70"}`}><FileCode2 size={12}/>{file.filename}</button>)}</div><span className="hidden text-[9px] text-slate-400 sm:inline">companies/{companyCode}/{currentFile.filename}</span></div>
          <div className="min-h-0 flex-1"><Suspense fallback={<div className="flex h-[600px] items-center justify-center text-xs text-slate-400"><LoaderCircle className="mr-2 animate-spin" size={14}/>Loading local code editor…</div>}><CodeEditor key={`${companyCode}-${selectedFile}`} height="600px" path={`${companyCode}/${currentFile.filename}`} language={currentFile.language} theme="vs-dark" value={document[selectedFile]} onChange={onFileChange} onMount={onEditorMount} saveViewState options={{ automaticLayout: true, minimap: { enabled: false }, fontSize: 12, lineHeight: 20, scrollBeyondLastLine: false, wordWrap: "on", tabSize: 2, padding: { top: 14, bottom: 14 }, renderLineHighlight: "line", bracketPairColorization: { enabled: true } }} /></Suspense></div>
          <div className="flex items-center justify-between border-t border-slate-200 bg-slate-50 px-3 py-2 text-[9px] text-slate-400"><span>{dirty ? "Draft has unsaved changes" : "Draft is saved"}</span><button type="button" onClick={() => void save()} disabled={busy !== null || !dirty} className="inline-flex items-center gap-1 rounded-md px-2 py-1 text-[10px] font-medium text-emerald-800 hover:bg-emerald-50 disabled:opacity-40"><Save size={11}/>Save file changes</button></div>
        </div>}

        {activeTab === "versions" && <DesignReleaseWorkspace companyCode={companyCode} draft={document} dirty={dirty} draftBusy={Boolean(busy || agentBusy)} />}

        {activeTab === "history" && <div className="grid min-h-[600px] flex-1 lg:grid-cols-[230px_minmax(0,1fr)]">
          <aside className="border-b border-slate-200 p-3 lg:border-b-0 lg:border-r"><div className="mb-2 flex items-center justify-between"><div><div className="text-xs font-semibold text-slate-800">Draft checkpoints</div><div className="mt-0.5 text-[9px] text-slate-400">AI saves, manual saves and restores</div></div><button type="button" onClick={() => void reloadCheckpoints()} title="Refresh history" className="grid size-7 place-items-center rounded-md text-slate-500 hover:bg-slate-100"><RefreshCw size={12}/></button></div>
            <div className="max-h-[500px] space-y-1 overflow-auto">{checkpoints.map(checkpoint => <button type="button" key={checkpoint.revision} onClick={() => void selectCheckpoint(checkpoint)} className={`w-full rounded-lg border px-2.5 py-2 text-left ${selectedCheckpoint?.checkpoint.revision === checkpoint.revision ? "border-emerald-300 bg-emerald-50" : "border-transparent hover:bg-slate-50"}`}><div className="flex items-center justify-between gap-2"><span className="text-[10px] font-medium capitalize text-slate-700">{checkpoint.source} save</span><span className="font-mono text-[8px] text-slate-400">{checkpoint.revision.slice(0, 8)}</span></div><div className="mt-1 text-[9px] text-slate-400">{new Date(checkpoint.createdAt).toLocaleString()}</div></button>)}{checkpoints.length === 0 && <div className="rounded-lg bg-slate-50 p-3 text-[10px] leading-4 text-slate-500">No checkpoints yet. Saving a draft creates the first one.</div>}</div>
          </aside>
          <div className="flex min-w-0 flex-col">
            {!selectedCheckpoint ? <div className="flex flex-1 items-center justify-center p-8 text-center text-xs text-slate-400">Select a checkpoint to inspect its source and compare it with the current draft.</div> : <>
              <div className="flex flex-wrap items-center justify-between gap-2 border-b border-slate-200 px-3 py-2"><div className="flex items-center gap-2"><select aria-label="History file" value={selectedFile} onChange={event => setSelectedFile(event.target.value as DesignFile)} className="h-8 rounded-md border border-slate-200 bg-white px-2 text-[10px] text-slate-700">{designFiles.map(file => <option key={file.key} value={file.key}>{file.filename}</option>)}</select><span className="text-[9px] text-slate-400">Original checkpoint vs current draft</span></div><button type="button" onClick={() => void restore(selectedCheckpoint.checkpoint.revision)} disabled={busy !== null} className="h-8 rounded-md border border-slate-200 px-2.5 text-[10px] font-medium text-slate-700 hover:bg-slate-50 disabled:opacity-50">{busy === "restore" ? "Restoring…" : "Restore checkpoint"}</button></div>
              {historyLoading ? <div className="flex flex-1 items-center justify-center text-xs text-slate-400"><LoaderCircle className="mr-2 animate-spin" size={14}/>Loading checkpoint…</div> : <div className="min-h-[520px] flex-1"><Suspense fallback={<div className="flex h-[560px] items-center justify-center text-xs text-slate-400"><LoaderCircle className="mr-2 animate-spin" size={14}/>Loading local code editor…</div>}><CodeDiff key={`${selectedCheckpoint.checkpoint.revision}-${selectedFile}`} height="560px" language={currentFile.language} original={selectedCheckpoint.design[selectedFile]} modified={document[selectedFile]} /></Suspense></div>}
            </>}
          </div>
        </div>}
      </section>
      <div role="separator" aria-orientation="vertical" aria-label="Resize AI chat panel" className={`fs-resize-handle ${rightOpen ? "" : "is-collapsed"}`} onPointerDown={event => startResize("right", event)} />
    </div>
  </section>;
}

function TabButton({ active, onClick, icon, label }: { active: boolean; onClick: () => void; icon: React.ReactNode; label: string }) {
  return <button type="button" role="tab" aria-selected={active} onClick={onClick} className={`inline-flex h-8 items-center gap-1.5 rounded-lg px-3 text-[11px] ${active ? "bg-slate-900 font-medium text-white" : "text-slate-500 hover:bg-slate-100 hover:text-slate-800"}`}>{icon}{label}</button>;
}

function ViewportButton({ selected, title, onClick, icon }: { selected: boolean; title: string; onClick: () => void; icon: React.ReactNode }) {
  return <button type="button" title={title} aria-label={`${title} viewport`} onClick={onClick} className={`grid size-8 place-items-center rounded-lg border ${selected ? "border-emerald-300 bg-emerald-50 text-emerald-800" : "border-slate-200 text-slate-500 hover:bg-slate-50"}`}>{icon}</button>;
}

function readAsDataUrl(file: File): Promise<string> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => typeof reader.result === "string" ? resolve(reader.result) : reject(new Error(`Could not read ${file.name}.`));
    reader.onerror = () => reject(new Error(`Could not read ${file.name}.`));
    reader.readAsDataURL(file);
  });
}
