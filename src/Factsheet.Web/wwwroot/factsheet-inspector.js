(() => {
  "use strict";

  const dataNode = document.getElementById("factsheet-editor-data");
  if (!dataNode || window.parent === window) return;
  let editor;
  try { editor = JSON.parse(dataNode.textContent || "{}"); } catch { return; }
  if (!/^[0-9a-f]{8}-[0-9a-f]{4}-[1-8][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i.test(editor.sessionId || "")
    || !/^[0-9a-f]{64}$/i.test(editor.revision || "")) return;

  const protocol = "factsheet.editor.v1";
  const ids = new Map();
  let chartDefinitions = [];
  try {
    const runtimeNode = document.getElementById("factsheet-runtime-data");
    const runtime = JSON.parse(runtimeNode?.textContent || "{}");
    chartDefinitions = Array.isArray(runtime.charts) ? runtime.charts : [];
  } catch { chartDefinitions = []; }
  document.querySelectorAll("[data-fs-id]").forEach(element => {
    if (!ids.has(element.getAttribute("data-fs-id"))) ids.set(element.getAttribute("data-fs-id"), element);
  });
  const overlay = document.createElement("div");
  overlay.className = "factsheet-editor-overlay";
  overlay.setAttribute("aria-hidden", "true");
  overlay.innerHTML = '<div class="factsheet-editor-outline"></div><span class="factsheet-editor-label"></span><div class="factsheet-editor-toolbar"></div>';
  document.body.append(overlay);
  const outline = overlay.querySelector(".factsheet-editor-outline");
  const label = overlay.querySelector(".factsheet-editor-label");
  const toolbar = overlay.querySelector(".factsheet-editor-toolbar");
  let mode = "inspect";
  let selectedId = "";
  let hoveredId = "";
  let resizeObserver;

  const send = (type, payload = {}) => window.parent.postMessage({ protocol, sessionId: editor.sessionId, type, payload }, window.location.origin);
  const targetFrom = target => target instanceof Element ? target.closest("[data-fs-id]") : null;
  const elementFor = id => typeof id === "string" ? ids.get(id) || null : null;
  const nameFor = element => element.getAttribute("data-fs-name") || element.getAttribute("data-chart") || element.localName;
  const typeFor = element => element.hasAttribute("data-chart") ? "chart"
    : /^(main|section|article|aside|header|footer|nav)$/.test(element.localName) ? "section"
      : /^(h[1-6]|p|span|strong|small|li|td|th|a|dt|dd)$/.test(element.localName) ? "text"
        : element.localName === "table" ? "table" : element.localName === "img" ? "image" : "block";
  const snapshot = element => {
    const styles = {};
    const computed = getComputedStyle(element);
    ["font-family", "font-size", "font-weight", "color", "text-align", "width", "height", "margin", "padding", "display", "grid-template-columns", "gap", "background-color", "border", "border-radius"]
      .forEach(property => { styles[property] = computed.getPropertyValue(property); });
    const text = element.children.length === 0 ? (element.textContent || "").trim().slice(0, 500) : "";
    const chartId = element.getAttribute("data-chart");
    const chartDefinition = chartId ? chartDefinitions.find(item => item?.id === chartId) : null;
    return {
      elementId: element.getAttribute("data-fs-id"), name: nameFor(element), type: typeFor(element),
      binding: element.getAttribute("data-fs-binding"), text, styles,
      chart: chartDefinition ? { type: chartDefinition.type, title: chartDefinition.title, color: chartDefinition.series?.[0]?.color || "" } : null
    };
  };
  const position = () => {
    const element = elementFor(hoveredId || selectedId);
    if (!element) { overlay.classList.remove("is-visible"); return; }
    const rect = element.getBoundingClientRect();
    if (rect.width <= 0 || rect.height <= 0) { overlay.classList.remove("is-visible"); return; }
    overlay.style.setProperty("--fs-top", `${Math.max(0, rect.top)}px`);
    overlay.style.setProperty("--fs-left", `${Math.max(0, rect.left)}px`);
    overlay.style.setProperty("--fs-width", `${rect.width}px`);
    overlay.style.setProperty("--fs-height", `${rect.height}px`);
    label.textContent = nameFor(element);
    overlay.classList.toggle("is-selected", element.getAttribute("data-fs-id") === selectedId);
    overlay.classList.toggle("is-hovered", element.getAttribute("data-fs-id") === hoveredId);
    toolbar.replaceChildren();
    if (selectedId && mode === "inspect") {
      const actions = [["Edit with AI", "edit-ai"], ["Duplicate", "duplicate"], ["Move up", "move-up"], ["Move down", "move-down"], ["Delete", "delete"]];
      for (const [title, action] of actions) {
        if (action === "edit-ai") {
          const button = document.createElement("button"); button.type = "button"; button.textContent = title; button.setAttribute("aria-label", title);
          button.addEventListener("click", event => { event.preventDefault(); event.stopPropagation(); send("edit-ai", { elementId: selectedId }); });
          toolbar.append(button);
        } else {
          const button = document.createElement("button"); button.type = "button"; button.textContent = title; button.setAttribute("aria-label", title);
          button.addEventListener("click", event => { event.preventDefault(); event.stopPropagation(); send("action", { elementId: selectedId, action }); });
          toolbar.append(button);
        }
      }
    }
    overlay.classList.add("is-visible");
  };
  const select = element => {
    if (!element) return;
    selectedId = element.getAttribute("data-fs-id") || "";
    hoveredId = selectedId;
    send("select", snapshot(element));
    position();
  };
  const onPointerOver = event => {
    if (mode !== "inspect") return;
    const element = targetFrom(event.target);
    if (!element || overlay.contains(element)) return;
    hoveredId = element.getAttribute("data-fs-id") || "";
    send("hover", { elementId: hoveredId || null });
    position();
  };
  const onPointerOut = event => {
    if (mode !== "inspect") return;
    const current = targetFrom(event.target);
    const next = targetFrom(event.relatedTarget);
    if (current && next && current === next) return;
    if (!next) { hoveredId = ""; send("hover", { elementId: null }); position(); }
  };
  const onClick = event => {
    if (mode !== "inspect") return;
    const element = targetFrom(event.target);
    if (!element || overlay.contains(event.target)) return;
    event.preventDefault(); event.stopPropagation();
    select(element);
  };
  document.addEventListener("pointerover", onPointerOver, true);
  document.addEventListener("pointerout", onPointerOut, true);
  document.addEventListener("click", onClick, true);
  document.addEventListener("keydown", event => { if (event.key === "Escape") { mode = "browse"; overlay.classList.remove("is-visible"); } }, true);
  window.addEventListener("scroll", position, true);
  window.addEventListener("resize", position);
  if (typeof ResizeObserver !== "undefined") { resizeObserver = new ResizeObserver(position); resizeObserver.observe(document.body); }
  window.addEventListener("message", event => {
    if (event.source !== window.parent || event.origin !== window.location.origin) return;
    const message = event.data;
    if (!message || typeof message !== "object" || Array.isArray(message) || message.protocol !== protocol || message.sessionId !== editor.sessionId || typeof message.type !== "string" || !message.payload || typeof message.payload !== "object" || Array.isArray(message.payload)) return;
    const payload = message.payload;
    if (message.type === "mode" && (payload.mode === "browse" || payload.mode === "inspect")) {
      mode = payload.mode;
      overlay.classList.toggle("is-browse", mode === "browse");
      if (mode === "browse") { hoveredId = ""; overlay.classList.remove("is-visible"); }
      else position();
    } else if (message.type === "select" && typeof payload.elementId === "string") {
      const element = elementFor(payload.elementId);
      if (element) { selectedId = payload.elementId; hoveredId = selectedId; position(); }
    } else if (message.type === "scroll" && typeof payload.elementId === "string") {
      const element = elementFor(payload.elementId);
      if (element) element.scrollIntoView({ behavior: "smooth", block: "center" });
    }
  });
  send("ready", { revision: editor.revision });
})();
