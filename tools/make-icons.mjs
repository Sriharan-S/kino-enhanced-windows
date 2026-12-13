// Regenerates src/Kino.App/Icons.g.cs from Fluent System Icons (MIT, https://github.com/microsoft/fluentui-system-icons),
// the icon family the roadmap names (C-23.4). Each icon's SVG path becomes XAML path markup for a PathIcon.
// Usage: node tools/make-icons.mjs   (behind a TLS-inspecting proxy: NODE_USE_SYSTEM_CA=1 node tools/make-icons.mjs)
import { writeFileSync } from "node:fs";

const VERSION = "1.1.347"; // @fluentui/svg-icons on npm
const SIZE = 20;
const ICONS = {
  Play: "play",
  Pause: "pause",
  Back10: "skip_back_10",
  Forward10: "skip_forward_10",
  Previous: "previous",
  Next: "next",
  VolumeLow: "speaker_1",
  VolumeHigh: "speaker_2",
  VolumeMuted: "speaker_mute",
  Picture: "image",
  Chapters: "bookmark_multiple",
  File: "document",
  Link: "link",
  YouTube: "video",
  MoveUp: "arrow_up",
  MoveDown: "arrow_down",
  Remove: "delete",
  Add: "add",
  AddFiles: "document_add",
  AddFolder: "folder_add",
  AddLink: "link_add",
  Match: "arrow_sync_circle",
  More: "more_horizontal",
  Subtitles: "closed_caption",
  Chat: "chat",
  Playlist: "text_bullet_list_ltr",
  Viewers: "people",
  FullScreen: "full_screen_maximize",
  ExitFullScreen: "full_screen_minimize",
  Settings: "settings",
  OpenFile: "folder_open",
  Lobby: "home",
  Leave: "arrow_exit",
};

// Drawn here, in the regular style's 1 px strokes with round ends, where Fluent has no close match.
const CUSTOM = {
  // Material Symbols' "graphic_eq" (Android's audio icon, owner request 2026-12-13): five bars, the middle one tallest.
  Audio: [[3, 1.5], [6.5, 4.5], [10, 7.5], [13.5, 4.5], [17, 1.5]]
    .map(([x, h]) => `M ${x - 0.5},${10 - h} A 0.5,0.5 0 0 1 ${x + 0.5},${10 - h} L ${x + 0.5},${10 + h} A 0.5,0.5 0 0 1 ${x - 0.5},${10 + h} Z`)
    .join(" "),
};

// Number of parameters per SVG path command.
const ARITY = { m: 2, l: 2, h: 1, v: 1, c: 6, s: 4, q: 4, t: 2, a: 7, z: 0 };

/**
 * Rewrites SVG path data as XAML path markup using only absolute M, L, C, Q, A and Z: WinUI misdraws some relative and
 * shorthand commands that SVG allows (compact numbers like "1.5.5", relative arcs, S and T).
 */
export function toXaml(d) {
  const out = [];
  let x = 0, y = 0, sx = 0, sy = 0; // current point, subpath start
  let lastC = null, lastQ = null; // last cubic / quadratic control point, for S and T
  const f = (n) => String(Math.round(n * 1000) / 1000);
  const pt = (px, py) => `${f(px)},${f(py)}`;
  for (const [cmd, p] of parse(d)) {
    const rel = cmd === cmd.toLowerCase();
    const ox = rel ? x : 0, oy = rel ? y : 0;
    const c = cmd.toUpperCase();
    let nextC = null, nextQ = null;
    if (c === "M") {
      x = ox + p[0]; y = oy + p[1]; sx = x; sy = y;
      out.push(`M ${pt(x, y)}`);
    } else if (c === "L" || c === "H" || c === "V") {
      if (c === "L") { x = ox + p[0]; y = oy + p[1]; }
      else if (c === "H") x = ox + p[0];
      else y = oy + p[0];
      out.push(`L ${pt(x, y)}`);
    } else if (c === "C" || c === "S") {
      const [x1, y1] = c === "C" ? [ox + p[0], oy + p[1]] : lastC ? [2 * x - lastC[0], 2 * y - lastC[1]] : [x, y];
      const q = c === "C" ? p.slice(2) : p;
      const x2 = ox + q[0], y2 = oy + q[1];
      x = ox + q[2]; y = oy + q[3];
      out.push(`C ${pt(x1, y1)} ${pt(x2, y2)} ${pt(x, y)}`);
      nextC = [x2, y2];
    } else if (c === "Q" || c === "T") {
      const [x1, y1] = c === "Q" ? [ox + p[0], oy + p[1]] : lastQ ? [2 * x - lastQ[0], 2 * y - lastQ[1]] : [x, y];
      const q = c === "Q" ? p.slice(2) : p;
      x = ox + q[0]; y = oy + q[1];
      out.push(`Q ${pt(x1, y1)} ${pt(x, y)}`);
      nextQ = [x1, y1];
    } else if (c === "A") {
      x = ox + p[5]; y = oy + p[6];
      out.push(`A ${pt(p[0], p[1])} ${f(p[2])} ${p[3]} ${p[4]} ${pt(x, y)}`);
    } else if (c === "Z") {
      x = sx; y = sy;
      out.push("Z");
    }
    lastC = nextC;
    lastQ = nextQ;
  }
  return "F1 " + out.join(" "); // F1: non-zero fill, as SVG; XAML's default is even-odd
}

/** Splits SVG path data into [command, numbers] pairs, one per segment (repeated parameters become their own segment). */
function parse(d) {
  const segments = [];
  let i = 0;
  const skip = () => {
    while (i < d.length && /[\s,]/.test(d[i])) i++;
  };
  const number = () => {
    skip();
    const m = /^[-+]?(?:\d*\.\d+|\d+\.?)(?:[eE][-+]?\d+)?/.exec(d.slice(i));
    if (!m) throw new Error(`number expected at ${i} in ${d}`);
    i += m[0].length;
    return Number(m[0]);
  };
  const flag = () => {
    skip();
    if (d[i] !== "0" && d[i] !== "1") throw new Error(`arc flag expected at ${i} in ${d}`);
    return Number(d[i++]);
  };
  let cmd = null;
  for (skip(); i < d.length; skip()) {
    if (/[a-zA-Z]/.test(d[i])) {
      cmd = d[i++];
      if (!(cmd.toLowerCase() in ARITY)) throw new Error(`unknown command ${cmd}`);
      if (cmd.toLowerCase() === "z") {
        segments.push([cmd, []]);
        continue;
      }
    } else if (!cmd || cmd.toLowerCase() === "z") {
      throw new Error(`parameters without a command at ${i} in ${d}`);
    } else if (cmd === "m" || cmd === "M") {
      cmd = cmd === "m" ? "l" : "L"; // after a move, repeated pairs are lines
    }
    const lower = cmd.toLowerCase();
    const params = lower === "a"
      ? [number(), number(), number(), flag(), flag(), number(), number()]
      : Array.from({ length: ARITY[lower] }, number);
    segments.push([cmd, params]);
  }
  return segments;
}

async function fetchIcon(name) {
  const url = `https://cdn.jsdelivr.net/npm/@fluentui/svg-icons@${VERSION}/icons/${name}_${SIZE}_regular.svg`;
  const res = await fetch(url);
  if (!res.ok) throw new Error(`${url}: ${res.status}`);
  const svg = await res.text();
  const paths = [...svg.matchAll(/<path[^>]*\sd="([^"]+)"/g)].map((m) => m[1]);
  if (paths.length === 0) throw new Error(`${name}: no path`);
  return paths.map(toXaml).join(" ");
}

const lines = [];
for (const [key, name] of Object.entries(ICONS)) lines.push(`    public const string ${key} = "${await fetchIcon(name)}";`);
for (const [key, path] of Object.entries(CUSTOM)) lines.push(`    public const string ${key} = "F1 ${path}";`);

writeFileSync(
  new URL("../src/Kino.App/Icons.g.cs", import.meta.url),
  `// <auto-generated>tools/make-icons.mjs from @fluentui/svg-icons ${VERSION} (Fluent System Icons, MIT licence,
// Copyright (c) Microsoft Corporation), and Audio drawn in the same style. Do not edit by hand.</auto-generated>
namespace Kino;

/// <summary>Path markup for <see cref="Microsoft.UI.Xaml.Controls.PathIcon"/>, ${SIZE} × ${SIZE}, regular style.</summary>
public static partial class Icons
{
${lines.join("\n")}

    /// <summary>The path markup of the icon with this name (e.g. "Play"), for XAML (<see cref="IconPath"/>).</summary>
    public static string Get(string name) => name switch
    {
${[...Object.keys(ICONS), ...Object.keys(CUSTOM)].map((k) => `        "${k}" => ${k},`).join("\n")}
        _ => throw new ArgumentException($"No icon named {name}", nameof(name)),
    };
}
`,
);
console.log(`wrote ${lines.length} icons`);
