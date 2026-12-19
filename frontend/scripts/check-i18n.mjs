#!/usr/bin/env node
// i18n residual checker: scans src/**/*.{ts,tsx} for CJK characters left
// outside comments. Prints a per-file residual table and a total baseline.
//
// Usage:
//   node scripts/check-i18n.mjs          report only, always exit 0
//   node scripts/check-i18n.mjs --strict  exit 1 when any residual remains
//
// Whitelist:
//   - Add `// i18n-ignore` to a line to exempt it (technical strings, tests).
//   - WHITELIST.files: files exempt entirely (tests, pure technical modules).
//   - WHITELIST.phrases: exact CJK phrases allowed anywhere (brand names).

import { readdirSync, readFileSync } from "node:fs";
import { join, relative } from "node:path";
import { fileURLToPath } from "node:url";

const ROOT = fileURLToPath(new URL("..", import.meta.url));
const SRC_DIR = join(ROOT, "src");

const WHITELIST = {
  files: new Set([
    // The dictionaries themselves are the translation source.
    "src/i18n/zh.ts",
    "src/i18n/en.ts",
    "src/i18n/ja.ts",
  ]),
  phrases: new Set([
    // Brand / proper nouns that must stay verbatim in both languages.
  ]),
};

const CJK = /[\u3000-\u303f\u3400-\u4dbf\u4e00-\u9fff\uf900-\ufaff\uff00-\uffef]/;

function walk(dir, out = []) {
  for (const entry of readdirSync(dir, { withFileTypes: true })) {
    const full = join(dir, entry.name);
    if (entry.isDirectory()) walk(full, out);
    else if (entry.name.endsWith(".ts") || entry.name.endsWith(".tsx")) out.push(full);
  }
  return out;
}

function stripComments(line, inBlock) {
  let text = line;
  let block = inBlock;
  if (block) {
    const end = text.indexOf("*/");
    if (end >= 0) {
      text = text.slice(end + 2);
      block = false;
    } else {
      return { text: "", block: true };
    }
  }
  let start = text.indexOf("/*");
  while (start >= 0) {
    const end = text.indexOf("*/", start + 2);
    if (end >= 0) {
      text = text.slice(0, start) + text.slice(end + 2);
      start = text.indexOf("/*");
    } else {
      text = text.slice(0, start);
      block = true;
      break;
    }
  }
  const lineComment = text.indexOf("//");
  if (lineComment >= 0) text = text.slice(0, lineComment);
  return { text, block };
}

const files = walk(SRC_DIR).sort();
const findings = [];

for (const file of files) {
  const rel = relative(ROOT, file).replaceAll("\\", "/");
  if (WHITELIST.files.has(rel)) continue;
  const lines = readFileSync(file, "utf8").split(/\r?\n/);
  let inBlock = false;
  lines.forEach((raw, idx) => {
    if (raw.includes("// i18n-ignore")) return;
    const { text, block } = stripComments(raw, inBlock);
    inBlock = block;
    if (!CJK.test(text)) return;
    if (WHITELIST.phrases.size > 0) {
      let residual = text;
      for (const phrase of WHITELIST.phrases) residual = residual.split(phrase).join("");
      if (!CJK.test(residual)) return;
    }
    findings.push({ file: rel, line: idx + 1, snippet: raw.trim() });
  });
}

const byFile = new Map();
for (const f of findings) {
  byFile.set(f.file, (byFile.get(f.file) ?? 0) + 1);
}

console.log("i18n residual check (src/**/*.{ts,tsx})");
console.log("=".repeat(48));
if (findings.length === 0) {
  console.log("No residual Chinese text outside comments.");
} else {
  for (const [file, count] of [...byFile.entries()].sort((a, b) => b[1] - a[1])) {
    console.log(`${String(count).padStart(4)}  ${file}`);
  }
  console.log("-".repeat(48));
  for (const f of findings) {
    console.log(`${f.file}:${f.line}  ${f.snippet}`);
  }
}
console.log("=".repeat(48));
console.log(`Total residual lines: ${findings.length}`);

if (process.argv.includes("--strict") && findings.length > 0) process.exit(1);
