(() => {
  "use strict";

  const dataElement = document.getElementById("factsheet-runtime-data");
  if (!dataElement) return;

  let runtimeData;
  try {
    runtimeData = JSON.parse(dataElement.textContent || "{}");
  } catch {
    document.querySelectorAll("[data-chart]").forEach(element => {
      element.textContent = "Chart data could not be read.";
    });
    return;
  }

  const getPath = (value, path) => {
    if (!path) return value;
    return path.split(".").filter(Boolean).reduce((current, key) => {
      if (current === null || current === undefined || typeof current !== "object") return undefined;
      if (!Object.prototype.hasOwnProperty.call(current, key)) return undefined;
      return current[key];
    }, value);
  };

  const chartRows = definition => {
    const source = runtimeData.sources?.[definition.source];
    if (!source?.available) return { error: source?.error || "Data source is unavailable." };

    let dataRoot = source;
    if (definition.source === "financial.datasets") {
      const dataset = source.datasets?.[definition.datasetCode];
      if (!dataset?.available) return { error: "This financial dataset has no published version." };
      dataRoot = dataset.data;
    }

    const rows = getPath(dataRoot, definition.dataPath);
    if (!Array.isArray(rows)) return { error: "Chart data must be an array of records." };
    return { rows };
  };

  const numericValue = value => {
    if (value === null || value === undefined || value === "") return null;
    if (typeof value === "number") return Number.isFinite(value) ? value : null;
    if (typeof value === "string" && value.trim()) {
      const parsed = Number(value);
      return Number.isFinite(parsed) ? parsed : null;
    }
    return null;
  };

  const renderChart = (element, definition) => {
    if (!window.Highcharts || typeof window.Highcharts.chart !== "function") {
      element.textContent = "Chart runtime unavailable. Stage the approved self-hosted Highcharts asset to enable charts.";
      return;
    }

    const resolved = chartRows(definition);
    if (resolved.error) {
      element.textContent = resolved.error;
      return;
    }

    const rows = resolved.rows;
    if (rows.length === 0) {
      element.textContent = "No published values are available for this chart.";
      return;
    }

    const categories = rows.map(row => {
      const value = getPath(row, definition.categoryField);
      return value === null || value === undefined ? "" : String(value);
    });

    if (definition.type === "donut") {
      const definitionSeries = definition.series[0];
      const points = rows.map(row => ({
        name: String(getPath(row, definition.categoryField) ?? ""),
        y: numericValue(getPath(row, definitionSeries.valueField)),
        color: definitionSeries.color || undefined
      }));
      window.Highcharts.chart(element, {
        chart: { type: "pie", backgroundColor: "transparent", animation: false },
        title: { text: definition.title },
        credits: { enabled: false },
        tooltip: { pointFormat: "<b>{point.y}</b>" },
        plotOptions: { pie: { innerSize: "58%", dataLabels: { enabled: true, format: "{point.name}" } } },
        series: [{ name: definitionSeries.name, data: points }]
      });
      return;
    }

    const series = definition.series.map(item => ({
      name: item.name,
      color: item.color || undefined,
      yAxis: item.metric === "marketVolume" ? 1 : 0,
      data: rows.map(row => numericValue(getPath(row, item.valueField)))
    }));
    const hasVolume = definition.series.some(item => item.metric === "marketVolume");
    const chartType = definition.type === "area" ? "area" : definition.type === "column" ? "column" : definition.type === "bar" ? "bar" : "line";

    window.Highcharts.chart(element, {
      chart: { type: chartType, backgroundColor: "transparent", animation: false },
      title: { text: definition.title },
      credits: { enabled: false },
      xAxis: { categories, tickLength: 0 },
      yAxis: hasVolume
        ? [{ title: { text: "Price" }, opposite: false }, { title: { text: "Volume" }, opposite: true }]
        : { title: { text: null } },
      tooltip: { shared: true },
      plotOptions: { series: { animation: false, marker: { enabled: rows.length < 50 } } },
      series
    });
  };

  const definitions = Array.isArray(runtimeData.charts) ? runtimeData.charts : [];
  document.querySelectorAll("[data-chart]").forEach(element => {
    const id = element.getAttribute("data-chart");
    const definition = definitions.find(chart => chart.id === id);
    if (!definition) {
      element.textContent = "This chart is not configured.";
      return;
    }
    renderChart(element, definition);
  });

  let lastPostedHeight = 0;
  const postHeight = () => {
    if (window.parent === window || typeof ResizeObserver === "undefined") return;
    let parentOrigin;
    try {
      parentOrigin = new URL(document.referrer).origin;
    } catch {
      return;
    }
    const configuredOrigins = new Set(runtimeData.allowedParentOrigins || []);
    if (parentOrigin !== window.location.origin && !configuredOrigins.has(parentOrigin)) return;
    const body = document.body;
    const marginBottom = Number.parseFloat(window.getComputedStyle(body).marginBottom) || 0;
    const bottom = body.getBoundingClientRect().bottom + window.scrollY + marginBottom;
    const height = Math.ceil(Math.max(1, bottom, body.scrollHeight));
    if (height > 100000 || height === lastPostedHeight) return;
    lastPostedHeight = height;
    window.parent.postMessage({ type: "factsheet.resize", height }, parentOrigin);
  };

  if (window.parent !== window && typeof ResizeObserver !== "undefined") {
    const observer = new ResizeObserver(postHeight);
    observer.observe(document.body);
    window.addEventListener("load", postHeight, { once: true });
  }
})();
