import { useMemo } from "react";
import { useTranslation } from "react-i18next";
import type { TextStyle } from "@/api/certificate-studio";

const mmPerPoint = 25.4 / 72;
const pxPerMm = 96 / 25.4;
let measure: CanvasRenderingContext2D | null;

// Measure in CSS pixels, then lay out in the same millimetres as the SVG viewBox.
function fitText(text: string, style: TextStyle, width: number, height: number, family: string) {
  measure ??= document.createElement("canvas").getContext("2d")!;
  const context = measure;
  function at(sizePt: number) {
    const size = sizePt * mmPerPoint;
    context.font = `${size * pxPerMm}px ${family}`;
    const fitsWidth = (line: string) => context.measureText(line).width <= width * pxPerMm;
    const lines: string[] = [];
    for (const paragraph of text.split(/\r?\n/)) {
      let line = "";
      for (const word of paragraph.trim().split(/\s+/)) {
        const joined = line ? line + " " + word : word;
        if (line && !fitsWidth(joined)) {
          lines.push(line);
          line = word;
        } else line = joined;
      }
      lines.push(line);
    }
    const lineHeight = size * 1.15;
    const fits = lines.length <= style.maxLines && lines.length * lineHeight <= height && lines.every(fitsWidth);
    return { lines, lineHeight, size, fits };
  }
  const full = at(style.sizePt);
  if (full.fits || style.overflow !== "shrink") return full;
  let lower = style.minSizePt;
  let upper = style.sizePt;
  let best = at(lower);
  if (!best.fits) return best;
  while (upper - lower > 0.1) {
    const middle = (lower + upper) / 2;
    const attempt = at(middle);
    if (attempt.fits) { lower = middle; best = attempt; }
    else upper = middle;
  }
  return best;
}

export function SceneText({ text, style, width, height }: { text: string; style: TextStyle; width: number; height: number }) {
  const { t } = useTranslation("studio");
  const family = style.fontId === "serif-v1" ? "Georgia, serif" : "Arial, sans-serif";
  const layout = useMemo(() => fitText(text, style, width, height, family), [text, style, width, height, family]);
  const x = style.align === "left" ? 0 : style.align === "center" ? width / 2 : width;
  const firstY = (height - (layout.lines.length - 1) * layout.lineHeight) / 2;
  return <svg width={width} height={height} overflow="hidden">
    <text dominantBaseline="central" fill={style.color} fontFamily={family} fontSize={layout.size}
      textAnchor={({ left: "start", center: "middle", right: "end" } as const)[style.align]}>
      {layout.lines.map((line, index) => <tspan key={index} x={x} y={firstY + index * layout.lineHeight}>{line}</tspan>)}
    </text>
    {!layout.fits && <g><title>{t("overflow")}</title><rect width={width} height={height} fill="none"
      stroke="var(--color-destructive)" strokeDasharray="2 1" vectorEffect="non-scaling-stroke" /></g>}
  </svg>;
}
