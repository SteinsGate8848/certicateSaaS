import { useRef } from "react";
import { useTranslation } from "react-i18next";
import { useQuery } from "@tanstack/react-query";
import { getFileDownloadUrl } from "@/api/files";
import type { Scene, SceneElement } from "@/api/certificate-studio";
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

export function StudioCanvas({ scene, scope }: { scene: Scene; scope: string }) {
  const { t } = useTranslation("studio");
  return <svg role="group" aria-label={t("canvas")} viewBox={`0 0 ${scene.page.widthMm} ${scene.page.heightMm}`}
    className="block w-full shadow-lg" style={{ backgroundColor: scene.page.backgroundColor }}>
    {scene.elements.map((element) => {
      const [x, y, width, height] = element.boxMm;
      return <g key={element.id} transform={`translate(${x} ${y})`}>
        {element.kind === "image" ? <PrivateImage element={element} scope={scope} />
          : <SceneText width={width} height={height} style={element.style}
              text={element.kind === "text" ? element.text : scene.fields.find((field) => field.key === element.fieldKey)?.sample ?? ""} />}
      </g>;
    })}
  </svg>;
}
