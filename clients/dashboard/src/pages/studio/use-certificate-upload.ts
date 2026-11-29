import { finalizeUpload, getFileMetadata } from "@/api/files";
import { useFileUpload, UploadError } from "@/hooks/use-file-upload";

export function useCertificateUpload(scope: string, ownerId: string, role: "reference" | "logo" | "signature" | "csv") {
  const uploader = useFileUpload({
    ownerType: role === "csv" ? "CertificateBatch" : "CertificateDraft",
    ownerId, category: "certificate-" + role, allowedExtensions: role === "csv" ? [".csv"] : [".png", ".jpg", ".jpeg"],
  });
  async function upload(file: File) {
    // Matching names may contain different bytes. Only identical content can resume this upload.
    if (file.size > 5 * 1024 * 1024) throw new UploadError("upload.tooLarge", { size: (file.size / 1024 / 1024).toFixed(1) + " MB", limit: "5 MB" });
    const digest = new Uint8Array(await crypto.subtle.digest("SHA-256", await file.arrayBuffer()));
    const fingerprint = Array.from(digest, (byte) => byte.toString(16).padStart(2, "0")).join("");
    const slot = JSON.stringify([scope, "upload", ownerId, role, file.name, file.type, fingerprint]);
    const storedId = sessionStorage.getItem(slot + ".stored");
    if (storedId) {
      // Finalize may have succeeded while the response was lost. Never PUT again to an available asset.
      const asset = await getFileMetadata(storedId);
      const finalized = asset.status === "PendingUpload" ? await finalizeUpload(storedId) : asset;
      sessionStorage.removeItem(slot + ".stored");
      sessionStorage.removeItem(slot);
      return finalized;
    }
    const key = sessionStorage.getItem(slot) ?? crypto.randomUUID();
    sessionStorage.setItem(slot, key);
    const asset = await uploader.upload(file, { key, onBytesStored: (id) => sessionStorage.setItem(slot + ".stored", id) });
    sessionStorage.removeItem(slot + ".stored");
    sessionStorage.removeItem(slot);
    return asset;
  }
  return { upload, progress: uploader.progress, isUploading: uploader.isUploading };
}
