
// Small real files for the loopback browser fixture. Each PDF carries the synthetic row's name.
export function certificatePdf(name: string, sample: boolean) {
  const escaped = name.replace(/[^ -~]/g, "?").replace(/[()\\]/g, "\\$&");
  const content = [
    "0.13 0.22 0.29 RG 3 w 24 24 794 547 re S",
    "BT /F1 28 Tf 90 395 Td (Certificate of Completion) Tj 0 -75 Td",
    "(" + escaped + ") Tj",
    sample ? "0.65 g /F1 36 Tf 0 -115 Td (SAMPLE - NOT FOR ISSUE) Tj" : "",
    "ET",
  ].join("\n");
  const objects = [
    "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
    "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 842 595] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
    "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
    "<< /Length " + Buffer.byteLength(content) + " >>\nstream\n" + content + "\nendstream",
  ];
  let pdf = "%PDF-1.4\n";
  const offsets = ["0000000000 65535 f "];
  objects.forEach((obj, n) => {
    offsets.push(String(Buffer.byteLength(pdf)).padStart(10, "0") + " 00000 n ");
    pdf += (n + 1) + " 0 obj\n" + obj + "\nendobj\n";
  });
  const end = Buffer.byteLength(pdf);
  return Buffer.from(pdf + "xref\n0 6\n" + offsets.join("\n") + "\ntrailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n" + end + "\n%%EOF\n");
}
