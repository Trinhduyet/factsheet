import { loader } from "@monaco-editor/react";
import * as monaco from "monaco-editor/editor/editor.api.js";
import "monaco-editor/language/json/monaco.contribution.js";
import "monaco-editor/language/css/monaco.contribution.js";
import "monaco-editor/language/html/monaco.contribution.js";
import editorWorker from "monaco-editor/editor/editor.worker.js?worker";
import jsonWorker from "monaco-editor/language/json/json.worker.js?worker";
import cssWorker from "monaco-editor/language/css/css.worker.js?worker";
import htmlWorker from "monaco-editor/language/html/html.worker.js?worker";

Object.assign(globalThis, {
  MonacoEnvironment: {
    getWorker(_moduleId: string, label: string) {
      if (label === "json") return new jsonWorker();
      if (["css", "scss", "less"].includes(label)) return new cssWorker();
      if (["html", "handlebars", "razor"].includes(label)) return new htmlWorker();
      return new editorWorker();
    },
  },
});

loader.config({ monaco });
