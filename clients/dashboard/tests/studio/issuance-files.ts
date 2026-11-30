import { crc32 } from "node:zlib";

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

export function archive(files: { name: string; bytes: Buffer }[]) {
  const records: Buffer[] = [], directory: Buffer[] = [];
  let offset = 0;
  for (const file of files) {
    const name = Buffer.from(file.name);
    const header = Buffer.alloc(30);
    header.writeUInt32LE(0x04034b50); header.writeUInt16LE(20, 4);
    header.writeUInt32LE(crc32(file.bytes), 14);
    header.writeUInt32LE(file.bytes.length, 18); header.writeUInt32LE(file.bytes.length, 22); header.writeUInt16LE(name.length, 26);
    const entry = Buffer.alloc(46);
    entry.writeUInt32LE(0x02014b50); entry.writeUInt16LE(20, 4); header.copy(entry, 6, 4, 30); entry.writeUInt32LE(offset, 42);
    records.push(header, name, file.bytes); directory.push(entry, name);
    offset += header.length + name.length + file.bytes.length;
  }
  const central = Buffer.concat(directory), end = Buffer.alloc(22);
  end.writeUInt32LE(0x06054b50); end.writeUInt16LE(files.length, 8); end.writeUInt16LE(files.length, 10);
  end.writeUInt32LE(central.length, 12); end.writeUInt32LE(offset, 16);
  return Buffer.concat([...records, central, end]);
}
