import { useTranslation } from "react-i18next";
import { Input } from "@/components/ui/input";
import type { BoxMm, Scene, SceneElement } from "@/api/certificate-studio";

export function Inspector({ element, page, readOnly, onChange }: {
  element?: SceneElement; page: Scene["page"]; readOnly: boolean; onChange: (element: SceneElement) => void;
}) {
  const { t } = useTranslation("studio");
  if (!element) return <p className="text-sm text-muted-foreground">{t("select")}</p>;
  const [x, y, width, height] = element.boxMm;
  const maxWidth = element.kind === "image" ? Math.min(page.widthMm - x, (page.heightMm - y) * width / height) : page.widthMm - x;
  const canEdit = !element.locked && !readOnly;
  return <fieldset disabled={!canEdit} className="grid gap-3 text-sm">
    <legend className="mb-3 font-semibold">{element.id}{element.locked ? " · " + t("locked") : ""}</legend>
    {element.kind === "text" && <label>{t("text")}<Input value={element.text} onChange={(e) => onChange({ ...element, text: e.target.value })}/></label>}
    {element.kind === "field" && <p>{t("field", { key: element.fieldKey })}</p>}
    <div className="grid grid-cols-2 gap-2">
      <label>{t("width")}<Input type="number" min="0.01" step="any" max={maxWidth} value={width}
        onChange={(e) => {
          const value = e.target.valueAsNumber;
          if (!(value > 0 && value <= maxWidth)) return;
          const box: BoxMm = [x, y, value, element.kind === "image" ? height * value / width : height];
          onChange({ ...element, boxMm: box });
        }}/></label>
      {element.kind !== "image" && <label>{t("size")}<Input type="number" min="0.01" max="400" step="any" value={element.style.sizePt}
        onChange={(e) => {
          const sizePt = e.target.valueAsNumber;
          if (sizePt > 0 && sizePt <= 400) onChange({ ...element, style: { ...element.style, sizePt, minSizePt: Math.min(sizePt, element.style.minSizePt) } });
        }}/></label>}
    </div>
    {element.kind !== "image" && <div className="grid grid-cols-2 gap-2">
      <label>{t("color")}<Input type="color" value={element.style.color} onChange={(e) => onChange({ ...element, style: { ...element.style, color: e.target.value } })}/></label>
      <label>{t("alignment")}<select className="block h-9 w-full rounded-md border bg-background px-2" value={element.style.align}
        onChange={(e) => onChange({ ...element, style: { ...element.style, align: e.target.value as "left" | "center" | "right" } })}>
        {(["left", "center", "right"] as const).map((align) => <option key={align} value={align}>{t(align)}</option>)}
      </select></label>
    </div>}
    <p className="text-xs tabular-nums text-muted-foreground">{t("position", { x, y })}</p>
  </fieldset>;
}
