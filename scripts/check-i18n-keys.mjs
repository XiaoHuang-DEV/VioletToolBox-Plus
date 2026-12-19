#!/usr/bin/env node
// Cross-check i18n dictionary coverage: every t("key") used in the UI must exist
// in both dictionaries, and both dictionaries must expose the same key set.
//
// Usage: node check-i18n-keys.mjs <frontend-dir>
import { readdirSync, readFileSync, statSync } from "node:fs";
import { join } from "node:path";

const root = process.argv[2];
if (!root) {
  console.error("usage: node check-i18n-keys.mjs <frontend-dir>");
  process.exit(2);
}

const read = (p) => readFileSync(p, "utf8");

// Collect every quoted key that appears on the left of a colon inside the object
// literal exported by zh.ts / en.ts. Nested objects are flattened with dots.
function collectKeys(file) {
  const src = read(file);
  const keys = new Set();
  const stack = [];
  let depth = 0;
  const lines = src.split("\n");
  for (const line of lines) {
    const open = line.match(/^\s*([A-Za-z_$][\w$]*)\s*:\s*\{\s*$/);
    if (open) {
      stack.push(open[1]);
      depth++;
      continue;
    }
    if (/^\s*\}\s*,?\s*$/.test(line)) {
      if (depth > 0) {
        stack.pop();
        depth--;
      }
      continue;
    }
    const leaf = line.match(/^\s*"([^"]+)"\s*:/) || line.match(/^\s*'([^']+)'\s*:/) || line.match(/^\s*([A-Za-z_$][\w$]*)\s*:\s*["'`]/);
    if (leaf) {
      keys.add([...stack, leaf[1]].join("."));
    }
  }
  return keys;
}

function walk(dir, out = []) {
  for (const name of readdirSync(dir)) {
    const p = join(dir, name);
    if (statSync(p).isDirectory()) walk(p, out);
    else if (/\.(tsx|ts)$/.test(name) && !p.includes(`${join("src", "i18n")}`)) out.push(p);
  }
  return out;
}

const zh = collectKeys(join(root, "src/i18n/zh.ts"));
const en = collectKeys(join(root, "src/i18n/en.ts"));
const ja = collectKeys(join(root, "src/i18n/ja.ts"));

const used = new Set();
for (const file of walk(join(root, "src"))) {
  for (const m of read(file).matchAll(/\bt\(\s*["'`]([^"'`]+)["'`]/g)) used.add(m[1]);
}

const missingZh = [...used].filter((k) => !zh.has(k)).sort();
const missingEn = [...used].filter((k) => !en.has(k)).sort();
const missingJa = [...used].filter((k) => !ja.has(k)).sort();
const onlyZh = [...zh].filter((k) => !en.has(k) || !ja.has(k)).sort();
const onlyEn = [...en].filter((k) => !zh.has(k)).sort();
const onlyJa = [...ja].filter((k) => !zh.has(k)).sort();
const unused = [...zh].filter((k) => !used.has(k) && !/^(common|shell)\./.test(k)).length;

console.log(`used keys: ${used.size}  zh: ${zh.size}  en: ${en.size}  ja: ${ja.size}`);
console.log(`missing in zh: ${missingZh.length}`);
for (const k of missingZh.slice(0, 20)) console.log(`  ${k}`);
console.log(`missing in en: ${missingEn.length}`);
for (const k of missingEn.slice(0, 20)) console.log(`  ${k}`);
console.log(`missing in ja: ${missingJa.length}`);
for (const k of missingJa.slice(0, 20)) console.log(`  ${k}`);
console.log(`missing in en or ja: ${onlyZh.length}`);
for (const k of onlyZh.slice(0, 20)) console.log(`  ${k}`);
console.log(`only in en: ${onlyEn.length}`);
for (const k of onlyEn.slice(0, 20)) console.log(`  ${k}`);
console.log(`only in ja: ${onlyJa.length}`);
for (const k of onlyJa.slice(0, 20)) console.log(`  ${k}`);
console.log(`unused entries: ${unused}`);
process.exit(missingZh.length || missingEn.length || missingJa.length || onlyZh.length || onlyEn.length || onlyJa.length ? 1 : 0);
