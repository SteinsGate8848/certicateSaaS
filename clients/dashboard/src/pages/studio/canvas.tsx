import { useRef, useState, type CSSProperties, type PointerEvent } from "react";
import { useTranslation } from "react-i18next";
import { useQuery } from "@tanstack/react-query";
import { getFileDownloadUrl } from "@/api/files";
import type { BoxMm, Scene, SceneElement } from "@/api/certificate-studio";
import { SceneText } from "./scene-text";

function PrivateImage({ element, scope }: { element: Extract<SceneElement, { kind: "image" }>; scope: string }) {
  const { t } = useTranslation("studio");
  const [,, width, height] = element.boxMm;
  const image = useQuery({
    queryKey: ["studio-image", scope, element.fileAssetId],
    queryFn: () => getFileDownloadUrl(element.fileAssetId, { inline: true }),
    refetchInterval: (query) => {
      const expires = query.state.data?.expiresAt;
      return expires ? Math.max(1000, Date.parse(expires) - Date.now() - 5000) : false;
    },
  });
  const lastRetry = useRef(0);
  if (!image.data) return <text x={width / 2} y={height / 2} textAnchor="middle" fontSize="3">{t(image.isError ? "image.error" : "loading")}</text>;
  return <image width={width} height={height} href={image.data.url}
    preserveAspectRatio={element.fit === "cover" ? "xMidYMid slice" : "xMidYMid meet"}
    onError={() => {
      // A revoked URL may fail before its stated expiry. Bound retries for a broken file.
      if (Date.now() - lastRetry.current > 5000) {
        lastRetry.current = Date.now();
        void image.refetch();
      }
    }} />;
}

function moveBox(box: BoxMm, dx: number, dy: number, page: Scene["page"]): BoxMm {
  const bounded = (value: number, max: number) => Math.round(Math.max(0, Math.min(value, max)) * 100) / 100;
  return [bounded(box[0] + dx, page.widthMm - box[2]), bounded(box[1] + dy, page.heightMm - box[3]), box[2], box[3]];
}

type Props = {
  scene: Scene; selected?: string; changed: string[]; readOnly: boolean; scope: string;
  onSelect?: (id?: string) => void;
  onMove?: (id: string, box: BoxMm) => void;
};
export function StudioCanvas({ scene, selected, changed, readOnly, scope, onSelect, onMove }: Props) {
  const { t } = useTranslation("studio");
  const paper = useRef<SVGSVGElement>(null);
  const drag = useRef<{ id: string; start: DOMPoint; original: BoxMm; pointer: number } | null>(null);
  const [moving, setMoving] = useState<{ id: string; box: BoxMm } | null>(null);

  function point(event: PointerEvent) {
    return new DOMPoint(event.clientX, event.clientY).matrixTransform(paper.current!.getScreenCTM()!.inverse());
  }
  function dragBox(event: PointerEvent) {
    const current = drag.current;
    if (!current || event.pointerId !== current.pointer) return null;
    const location = point(event);
    return { id: current.id, box: moveBox(current.original, location.x - current.start.x, location.y - current.start.y, scene.page) };
  }

  return <svg ref={paper} aria-label={t("canvas")} role="group" viewBox={`0 0 ${scene.page.widthMm} ${scene.page.heightMm}`}
    className="studio-paper block select-none shadow-lg"
    style={{ backgroundColor: scene.page.backgroundColor, "--paper-ratio": scene.page.widthMm / scene.page.heightMm } as CSSProperties}
    onPointerDown={() => onSelect?.(undefined)}
    onPointerMove={(event) => { const next = dragBox(event); if (next) setMoving(next); }}
    onPointerCancel={() => { drag.current = null; setMoving(null); }}
    onPointerUp={(event) => {
      const next = dragBox(event);
      if (next && drag.current && !readOnly && (next.box[0] !== drag.current.original[0] || next.box[1] !== drag.current.original[1])) onMove?.(next.id, next.box);
      drag.current = null;
      setMoving(null);
    }}>
    {scene.elements.map((element) => {
      const [x, y, width, height] = moving?.id === element.id ? moving.box : element.boxMm;
      const active = selected === element.id;
      const highlight = active || changed.includes(element.id);
      return <g key={element.id} transform={`translate(${x} ${y})`} role={onSelect ? "button" : undefined} tabIndex={onSelect ? 0 : undefined}
        aria-label={element.id} aria-pressed={onSelect ? active : undefined} className="outline-none" style={{ touchAction: "none", cursor: !onSelect ? "default" : element.locked || readOnly ? "pointer" : "move" }}
        onFocus={() => onSelect?.(element.id)}
        onPointerDown={(event) => {
          event.stopPropagation();
          if (event.button !== 0 || !event.isPrimary) return;
          if (!onSelect) return;
          onSelect(element.id);
          event.currentTarget.focus();
          if (readOnly || element.locked) return;
          event.currentTarget.setPointerCapture(event.pointerId);
          drag.current = { id: element.id, original: element.boxMm, start: point(event), pointer: event.pointerId };
        }}
        onKeyDown={(event) => {
          if (event.key === "Escape") { onSelect?.(undefined); return; }
          if (readOnly || element.locked) return;
          const delta: Record<string, [number, number]> = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] };
          const step = delta[event.key];
          if (!step) return;
          event.preventDefault();
          onMove?.(element.id, moveBox(element.boxMm, step[0], step[1], scene.page));
        }}>
        <rect width={width} height={height} fill="transparent" />
        {element.kind === "image" ? <PrivateImage element={element} scope={scope} />
          : <SceneText width={width} height={height} style={element.style}
              text={element.kind === "text" ? element.text : scene.fields.find((field) => field.key === element.fieldKey)?.sample ?? ""} />}
        {highlight && <rect width={width} height={height} fill="none" pointerEvents="none" stroke="var(--color-primary)"
          strokeWidth={changed.includes(element.id) ? 2 : 1} vectorEffect="non-scaling-stroke" />}
      </g>;
    })}
  </svg>;
}
