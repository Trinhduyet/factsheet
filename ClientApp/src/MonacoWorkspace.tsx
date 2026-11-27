import Editor, { type EditorProps } from "@monaco-editor/react";
import { useEffect, useRef } from "react";
import { editor } from "monaco-editor/editor/editor.api.js";
import "./lib/monacoSetup";

type CodeEditorProps = EditorProps;
type CodeDiffProps = {
  original: string;
  modified: string;
  language: string;
  height: string;
};

export function CodeEditor(props: CodeEditorProps) {
  return <Editor {...props} />;
}

export function CodeDiff({ original, modified, language, height }: CodeDiffProps) {
  const container = useRef<HTMLDivElement>(null);
  const models = useRef<editor.IDiffEditorModel | null>(null);

  useEffect(() => {
    if (!container.current) return;
    const diff = editor.createDiffEditor(container.current, {
      theme: "vs-dark",
      readOnly: true,
      renderSideBySide: true,
      automaticLayout: true,
      minimap: { enabled: false },
      fontSize: 11,
      wordWrap: "on",
      scrollBeyondLastLine: false,
    });
    const originalModel = editor.createModel("", language);
    const modifiedModel = editor.createModel("", language);
    const current = { original: originalModel, modified: modifiedModel };
    diff.setModel(current);
    models.current = current;
    return () => {
      models.current = null;
      diff.setModel(null);
      diff.dispose();
      originalModel.dispose();
      modifiedModel.dispose();
    };
  }, [language]);

  useEffect(() => {
    const current = models.current;
    if (!current) return;
    if (current.original.getValue() !== original) current.original.setValue(original);
    if (current.modified.getValue() !== modified) current.modified.setValue(modified);
  }, [language, original, modified]);

  return <div ref={container} style={{ height }} aria-label="Design source comparison" />;
}
