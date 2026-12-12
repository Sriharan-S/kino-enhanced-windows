// Makes src/Kino.Core/Chat/emoji.txt, the emoji picker's list, from Unicode's emoji-test.txt
// (https://unicode.org/Public/emoji/latest/emoji-test.txt, downloaded by hand):
//   node tools/make-emoji.mjs path/to/emoji-test.txt
// Kept: fully-qualified emoji up to Emoji 14.0 (what Segoe UI Emoji draws on current Windows), without skin-tone
// variants, in Unicode's order; the Component group (skin tones and hair parts on their own) is left out.
// Output: "# <group>" lines, then "<emoji>\t<name>" lines.
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const MAX_VERSION = 14.0;
const source = process.argv[2];
if (!source) {
  console.error("usage: node tools/make-emoji.mjs path/to/emoji-test.txt");
  process.exit(1);
}
const out = [];
let group = null;
let count = 0;
for (const line of fs.readFileSync(source, "utf8").split(/\r?\n/)) {
  const g = /^# group: (.+)$/.exec(line);
  if (g) {
    group = g[1].trim();
    if (group !== "Component") out.push(`# ${group}`);
    continue;
  }
  const m = /^([0-9A-F ]+?)\s*; fully-qualified\s*# (\S+) E(\d+\.\d+) (.+)$/.exec(line);
  if (!m || group === null || group === "Component") continue;
  const cps = m[1].trim().split(/\s+/).map((h) => parseInt(h, 16));
  if (cps.some((c) => c >= 0x1f3fb && c <= 0x1f3ff)) continue; // skin tones: the default (yellow) one only
  if (parseFloat(m[3]) > MAX_VERSION) continue;
  out.push(`${String.fromCodePoint(...cps)}\t${m[4].trim()}`);
  count++;
}
const target = path.join(path.dirname(fileURLToPath(import.meta.url)), "..", "src", "Kino.Core", "Chat", "emoji.txt");
fs.writeFileSync(target, out.join("\n") + "\n");
console.log(`${count} emoji written to ${path.relative(process.cwd(), target)}`);
