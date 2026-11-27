import { useEffect, useState } from "react";
import { ChevronDown, ChevronRight, Copy, Eye, EyeOff, GripVertical, Layers3, Plus, Trash2, WandSparkles } from "lucide-react";

export type StructureNode = {
  id: string;
  name: string;
  type: string;
  binding?: string | null;
  editable?: boolean;
  text?: string | null;
  children: StructureNode[];
};

export type VisualAction = {
  elementId: string;
  action: "set-text" | "set-style" | "rename" | "hide" | "show" | "delete" | "duplicate" | "move-up" | "move-down" | "add-section" | "set-chart";
  property?: string;
  value?: string;
  targetId?: string;
};

export type VisualSelection = { elementId: string; name?: string; type?: string; binding?: string | null; text?: string; styles?: Record<string, string>; chart?: { type?: string; title?: string; color?: string } | null };

type Props = {
  tree: StructureNode[];
  selectedId: string | null;
  selection: VisualSelection | null;
  hoverId: string | null;
  busy: boolean;
  onSelect: (id: string) => void;
  onEdit: (action: VisualAction) => void;
  onEditWithAi: () => void;
};

const typography = [
  ["font-family", "Font family"], ["font-size", "Font size"], ["font-weight", "Font weight"],
  ["color", "Color"], ["text-align", "Alignment"],
] as const;
const layout = [
  ["width", "Width"], ["height", "Height"], ["margin", "Margin"], ["padding", "Padding"],
  ["display", "Display"], ["grid-template-columns", "Grid columns"], ["gap", "Gap"],
  ["background-color", "Background"], ["border", "Border"], ["border-radius", "Radius"],
] as const;

function flatten(nodes: StructureNode[]): StructureNode[] { return nodes.flatMap(node => [node, ...flatten(node.children ?? [])]); }

export function VisualInspectorPanel({ tree, selectedId, selection, hoverId, busy, onSelect, onEdit, onEditWithAi }: Props) {
  const [expanded, setExpanded] = useState<Record<string, boolean>>({});
  const [treeFilter, setTreeFilter] = useState("");
  const nodes = flatten(tree);
  const selected = nodes.find(node => node.id === selectedId);
  const type = (selected?.type ?? selection?.type ?? "").toLowerCase();
  const editable = selected?.editable === true;

  const renderNodes = (items: StructureNode[], depth = 0): React.ReactNode => items.map(node => {
    const children = node.children ?? [];
    const isExpanded = expanded[node.id] !== false;
    const matches = `${node.name} ${node.type} ${node.binding ?? ""}`.toLowerCase().includes(treeFilter.toLowerCase());
    const descendantsMatch = treeFilter && flatten(children).some(child => `${child.name} ${child.type} ${child.binding ?? ""}`.toLowerCase().includes(treeFilter.toLowerCase()));
    if (treeFilter && !matches && !descendantsMatch) return null;
    return <div key={node.id}>
      <div className={`fs-tree-row ${selectedId === node.id ? "is-selected" : hoverId === node.id ? "is-hovered" : ""}`} style={{ paddingLeft: 10 + depth * 14 }}>
        {children.length > 0 ? <button type="button" className="fs-tree-chevron" onClick={() => setExpanded(current => ({ ...current, [node.id]: !isExpanded }))} aria-label={`${isExpanded ? "Collapse" : "Expand"} ${node.name}`}>{isExpanded ? <ChevronDown size={13} /> : <ChevronRight size={13} />}</button> : <span className="fs-tree-chevron" />}
        <button type="button" className="fs-tree-item" onClick={() => onSelect(node.id)} title={`${node.name} · ${node.type}`}><span className="fs-tree-type">{node.type === "section" ? <Layers3 size={13} /> : <GripVertical size={13} />}</span><span className="truncate">{node.name || node.type}</span>{node.binding && <span className="fs-tree-binding" title={node.binding}>●</span>}</button>
      </div>
      {children.length > 0 && (isExpanded || Boolean(treeFilter)) && renderNodes(children, depth + 1)}
    </div>;
  });

  const edit = (action: VisualAction["action"], property?: string, value?: string) => {
    if (selectedId) onEdit({ elementId: selectedId, action, property, value });
  };

  return <div className="fs-inspector-layout">
    <div className="fs-tree-pane">
      <div className="fs-panel-heading"><div><strong>Section tree</strong><span>{nodes.length} elements</span></div></div>
      <div className="fs-tree-search"><input aria-label="Filter section tree" value={treeFilter} onChange={event => setTreeFilter(event.target.value)} placeholder="Find an element…" /></div>
      <div className="fs-tree-scroll" role="tree" aria-label="Factsheet structure">
        {tree.length ? renderNodes(tree) : <div className="fs-inspector-empty">No sections detected in this draft. Add <code>data-fs-id</code> attributes to edit elements directly.</div>}
      </div>
    </div>
    <div className="fs-properties-pane">
      <div className="fs-panel-heading"><div><strong>Properties</strong><span>{selected ? selected.type : "Select an element"}</span></div></div>
      {!selected ? <div className="fs-inspector-empty">Select an element in the preview or section tree to inspect it.</div> : <div className="fs-property-scroll">
        <div className="fs-selection-summary"><strong>{selected.name}</strong><span>{selected.id}</span>{selected.binding && <small>Binding · {selected.binding}</small>}</div>
        {!editable && <div className="fs-property-hint">This element has an automatic ID. Add a stable <code>data-fs-id</code> in Code or use AI to edit the source safely.</div>}
        {editable && <>
          <PropertyInput key={`${selected.id}:name`} label="Element name" value={selected.name} disabled={busy} onCommit={value => edit("rename", undefined, value)} />
          {(type === "text" || type === "heading" || type === "paragraph" || type === "block") && <PropertyInput key={`${selected.id}:text`} label="Text content" value={selection?.text ?? selected.text ?? ""} multiline disabled={busy} onCommit={value => edit("set-text", undefined, value)} />}
          {type === "chart" && <><div className="fs-property-group-title">Chart</div><PropertyInput key={`${selected.id}:chart-type`} label="Type" value={selection?.chart?.type ?? ""} placeholder="line, area, column…" disabled={busy} onCommit={value => edit("set-chart", "type", value)} /><PropertyInput key={`${selected.id}:chart-title`} label="Title" value={selection?.chart?.title ?? ""} disabled={busy} onCommit={value => edit("set-chart", "title", value)} /><PropertyInput key={`${selected.id}:chart-color`} label="Color" value={selection?.chart?.color ?? ""} placeholder="#005a70" disabled={busy} onCommit={value => edit("set-chart", "color", value)} /></>}
          <div className="fs-property-group-title">Typography</div>
          {typography.map(([property, label]) => <PropertyInput key={`${selected.id}:${property}`} label={label} value={selection?.styles?.[property] ?? ""} disabled={busy} onCommit={value => edit("set-style", property, value)} />)}
          <div className="fs-property-group-title">Layout</div>
          {layout.map(([property, label]) => <PropertyInput key={`${selected.id}:${property}`} label={label} value={selection?.styles?.[property] ?? ""} disabled={busy} onCommit={value => edit("set-style", property, value)} />)}
          {type === "section" && <><div className="fs-property-group-title">Section</div><div className="fs-section-actions"><Action label="Add section" icon={<Plus size={13}/>} onClick={() => { const heading = window.prompt("New section heading"); if (heading?.trim()) edit("add-section", undefined, heading.trim()); }} disabled={busy}/><Action label="Duplicate" icon={<Copy size={13}/>} onClick={() => edit("duplicate")} disabled={busy}/><Action label="Move up" icon={<ChevronRight className="-rotate-90" size={13}/>} onClick={() => edit("move-up")} disabled={busy}/><Action label="Move down" icon={<ChevronRight className="rotate-90" size={13}/>} onClick={() => edit("move-down")} disabled={busy}/><Action label="Hide" icon={<EyeOff size={13}/>} onClick={() => edit("hide")} disabled={busy}/><Action label="Show" icon={<Eye size={13}/>} onClick={() => edit("show")} disabled={busy}/><Action label="Delete" icon={<Trash2 size={13}/>} onClick={() => { if (window.confirm(`Delete ${selected.name}?`)) edit("delete"); }} disabled={busy} danger/></div></>}
        </>}
        <button type="button" className="fs-ai-edit-link" onClick={onEditWithAi}><WandSparkles size={14}/>Edit selected element with AI</button>
      </div>}
    </div>
  </div>;
}

function PropertyInput({ label, value, placeholder, disabled, multiline, onCommit }: { label: string; value: string; placeholder?: string; disabled: boolean; multiline?: boolean; onCommit: (value: string) => void }) {
  const [draft, setDraft] = useState(value);
  useEffect(() => setDraft(value), [value]);
  const commit = () => { if (draft !== value) onCommit(draft); };
  return <label className="fs-property-field"><span>{label}</span>{multiline ? <textarea value={draft} onChange={event => setDraft(event.target.value)} onBlur={commit} onKeyDown={event => { if (event.key === "Enter" && (event.ctrlKey || event.metaKey)) { event.currentTarget.blur(); } }} disabled={disabled} rows={3} /> : <input value={draft} onChange={event => setDraft(event.target.value)} onBlur={commit} onKeyDown={event => { if (event.key === "Enter") event.currentTarget.blur(); }} disabled={disabled} placeholder={placeholder} />}</label>;
}

function Action({ label, icon, disabled, danger, onClick }: { label: string; icon: React.ReactNode; disabled: boolean; danger?: boolean; onClick: () => void }) {
  return <button type="button" className={danger ? "is-danger" : ""} onClick={onClick} disabled={disabled}>{icon}{label}</button>;
}
