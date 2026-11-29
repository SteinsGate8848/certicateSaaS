import { useState } from "react";
import { useTranslation } from "react-i18next";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import type { Scene } from "@/api/certificate-studio";
import { operators, type Filter, type Roster, type Rules, type Suggestion } from "@/api/certificate-batches";
import { SampleTable } from "./roster-upload";

export const selectStyle = "min-w-0 rounded-md border bg-background px-2 py-1.5 text-sm";
const takesValue = (op: Filter["op"]) => op === "equals" || op === "notEquals";

export function RosterRules({ roster, fields, initial, suggestion, disabled, onSuggest, onValidate }: {
  roster: Roster; fields: Scene["fields"]; initial?: Rules; suggestion: Suggestion | null; disabled: boolean;
  onSuggest: (prompt: string) => void; onValidate: (rules: Rules) => void;
}) {
  const { t } = useTranslation("studio");
  const [mapping, setMapping] = useState(() => Object.fromEntries((initial?.mapping ?? roster.suggestedMappings).map((m) => [m.fieldKey, m.columnId])));
  const [filters, setFilters] = useState<Filter[]>(initial?.filters ?? []);
  const [dateInputFormat, setDateFormat] = useState(initial?.dateInputFormat ?? "yyyy-MM-dd");
  const [prompt, setPrompt] = useState("");
  const columns = roster.columns.map((c) => <option key={c.id} value={c.id}>{c.letter} · {c.header}</option>);
  const sampleRows = roster.samples.map((row) => roster.columns.map((c) => row.values[c.id] ?? ""));
  const canSuggest = !disabled && !!prompt.trim();
  const canAdd = !disabled && roster.columns.length > 0;
  function replace(index: number, patch: Filter) { setFilters(filters.map((f, i) => i === index ? patch : f)); }
  function validate() {
    const rules = {
      mapping: fields.filter((f) => mapping[f.key]).map((f) => ({ fieldKey: f.key, columnId: mapping[f.key] })),
      filters: filters.map(({ op, columnId, value }) => takesValue(op) ? { columnId, op, value: value ?? "" } : { columnId, op }),
      dateInputFormat,
    };
    onValidate(rules);
  }
  return <div className="space-y-4">
    <section className="rounded-lg border bg-card p-5"><h2 className="text-lg font-semibold">{t("csv.summary", { count: roster.recordCount })}</h2>
      <SampleTable headers={roster.columns.map((c) => c.header)} samples={sampleRows} /></section>
    <form id="mapping" onSubmit={(e) => { e.preventDefault(); validate(); }} className="space-y-4 rounded-lg border bg-card p-5">
      <h2 className="text-lg font-semibold">{t("rules.mapping")}</h2>
      <fieldset disabled={disabled} className="grid gap-3 sm:grid-cols-2">
        {fields.map((f) => <label className="grid gap-1" key={f.key}>{f.label}{f.required && " *"}
          <select className={selectStyle} required={f.required} value={mapping[f.key] ?? ""}
            onChange={(e) => setMapping({ ...mapping, [f.key]: e.target.value })}>
            <option value="">{t("rules.unmapped")}</option>{columns}
          </select></label>)}
        <label className="grid gap-1">{t("rules.date")}<select className={selectStyle} value={dateInputFormat} onChange={(e) => setDateFormat(e.target.value)}>
          {["yyyy-MM-dd", "MM/dd/yyyy", "dd/MM/yyyy"].map((format) => <option key={format}>{format}</option>)}</select></label>
      </fieldset>
      <h2 className="text-lg font-semibold">{t("rules.filter")}</h2>
      <div className="flex flex-wrap items-end gap-2"><label className="grow">{t("rules.prompt")}<Input value={prompt} disabled={disabled} onChange={(e) => setPrompt(e.target.value)} /></label>
        <Button type="button" variant="outline" disabled={!canSuggest} onClick={() => onSuggest(prompt.trim())}>{t("rules.suggest")}</Button></div>
      {suggestion && <aside className="space-y-2 rounded border p-3"><p>{suggestion.explanation}</p>
        {suggestion.filters.map((f, i) => { const col = roster.columns.find((c) => c.id === f.columnId);
          return <p key={i}>{col?.letter} · {col?.header} {t(`op.${f.op}`)} {f.value}</p>; })}
        <Button type="button" variant="outline" disabled={disabled} onClick={() => setFilters(suggestion.filters)}>{t("rules.use")}</Button></aside>}
      <fieldset disabled={disabled} className="space-y-2"><legend>{t("rules.and")}</legend>
        {filters.map((f, i) => <div className="flex flex-wrap gap-2" key={i}>
          <select aria-label={t("rules.column", { n: i + 1 })} className={selectStyle} value={f.columnId} onChange={(e) => replace(i, { ...f, columnId: e.target.value })}>{columns}</select>
          <select aria-label={t("rules.operator", { n: i + 1 })} className={selectStyle} value={f.op} onChange={(e) => replace(i, { ...f, op: e.target.value as Filter["op"] })}>
            {operators.map((op) => <option key={op} value={op}>{t(`op.${op}`)}</option>)}</select>
          {takesValue(f.op) && <Input className="w-40" aria-label={t("rules.value", { n: i + 1 })} value={f.value ?? ""} onChange={(e) => replace(i, { ...f, value: e.target.value })} />}
          <Button variant="ghost" type="button" onClick={() => setFilters(filters.filter((_, n) => n !== i))}>{t("rules.remove")}</Button>
        </div>)}
        <Button type="button" variant="outline" disabled={!canAdd} onClick={() => setFilters([...filters, { columnId: roster.columns[0].id, op: "equals", value: "" }])}>{t("rules.add")}</Button>
      </fieldset>
      <Button type="submit" disabled={disabled}>{t("rules.validate")}</Button>
    </form></div>;
}
