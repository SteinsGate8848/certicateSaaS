import { useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { useCertificateUpload } from "./use-certificate-upload";
import { describeUploadError } from "@/hooks/use-file-upload";

type Props = {
  scope: string;
  draftId: string;
  assetRole: "reference" | "signature" | "logo";
  adding?: boolean;
  disabled: boolean;
  onBusy: (busy: boolean) => void;
  onAvailable: (fileId: string, name: string) => void;
};

export function AssetUpload({ scope, draftId, assetRole: role, adding, disabled, onBusy, onAvailable }: Props) {
  const { t } = useTranslation("studio");
  const { t: common } = useTranslation("common");
  const { upload, progress, isUploading } = useCertificateUpload(scope, draftId, role);
  const running = useRef(false);
  const [error, setError] = useState("");
  const canChooseFile = !disabled && !isUploading;
  async function uploadAsset(file: File) {
    if (running.current || disabled) return;
    running.current = true;
    onBusy(true);
    setError("");
    try {
      const asset = await upload(file);
      if (asset.status !== "Available" || asset.scanStatus !== 1) {
        setError(t("asset.unavailable"));
        return;
      }
      onAvailable(asset.id, file.name);
    } catch (cause) {
      setError(describeUploadError(cause, common));
    } finally {
      running.current = false;
      onBusy(false);
    }
  }
  return <div className="space-y-1 text-xs">
    <label className="block">{t(adding && role === "logo" ? "asset.addLogo" : adding && role === "signature" ? "asset.addSignature" : `asset.${role}`)}
      <input className="block w-full" type="file" accept="image/png,image/jpeg" disabled={!canChooseFile}
        onChange={(event) => {
          const file = event.target.files?.[0];
          event.target.value = "";
          if (file) void uploadAsset(file);
        }} />
    </label>
    {isUploading && <p role="status">{t("asset.uploading", { percent: progress?.percent ?? 0 })}</p>}
    {error && <p role="alert">{error}</p>}
  </div>;
}
