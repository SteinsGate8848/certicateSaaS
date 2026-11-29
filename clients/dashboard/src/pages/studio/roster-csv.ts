// UTF-8 is decoded before parsing. Track physical lines separately from CSV records.
export function* csvRecords(text: string) {
  let values: string[] = [];
  let value = "";
  let quoted = false;
  let closed = false;
  let line = 1;
  let start = 1;
  for (let i = text.charCodeAt(0) === 0xfeff ? 1 : 0; i < text.length; i++) {
    const char = text[i];
    if (char === "\0") throw new Error("csv.encoding");
    if (char === "\r" || char === "\n") {
      const newline = char === "\r" && text[i + 1] === "\n" ? "\r\n" : char;
      i += newline.length - 1;
      if (quoted) value += newline;
      else {
        // A blank physical line has no record. A quoted empty cell does.
        if (values.length || value || closed) yield { values: [...values, value], start, end: line };
        values = [];
        value = "";
        closed = false;
        start = line + 1;
      }
      line++;
    } else if (char === '"') {
      if (quoted && text[i + 1] === '"') { value += '"'; i++; }
      else if (quoted) { quoted = false; closed = true; }
      else if (!value && !closed) quoted = true;
      else throw new Error("csv.quotes");
    } else if (char === "," && !quoted) {
      if (values.length >= 16383) throw new Error("csv.columns");
      values.push(value);
      value = "";
      closed = false;
    } else {
      if (closed) throw new Error("csv.quotes");
      value += char;
    }
  }
  if (quoted) throw new Error("csv.quotes");
  if (values.length || value || closed) yield { values: [...values, value], start, end: line };
}

export function columnLetter(index: number): string {
  let label = "";
  for (let n = index + 1; n > 0; n = Math.floor((n - 1) / 26)) {
    label = String.fromCharCode(65 + (n - 1) % 26) + label;
  }
  return label;
}

export function previewCsv(text: string) {
  const records = csvRecords(text);
  const first = records.next();
  if (first.done) throw new Error("csv.empty");
  const headers = first.value.values;
  let count = 0;
  const samples: string[][] = [];
  for (const record of records) {
    if (record.values.length !== headers.length) throw new Error("csv.width");
    count++;
    if (samples.length < 5) samples.push(record.values);
  }
  if (!count) throw new Error("csv.empty");
  return { headers, count, samples };
}
