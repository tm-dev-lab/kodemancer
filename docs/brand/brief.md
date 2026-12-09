# Kodemancer: brand brief

> Status: delivered 2026-12-09. The approved identity is in [identity/](identity/) (start with
> `identity/board.png` and `identity/guide.md`; colors and fonts in `identity/tokens.json`).

Use this brief to generate the full visual identity: logo, app icon, color, typography, motion
and voice. It describes the product and its character. It deliberately does not prescribe
imagery: the designer (human or model) chooses the form.

## The product in one line

Kodemancer is a native Windows app where AI agents write code for you, and nothing reaches your
project until it is proven: tests run by the app, an independent reviewer approves it, and every
task leaves a receipt.

Tagline: **The coding agent that proves what it delivered.**
Endorsement: **A TM Dev Lab solution.** (TM Dev Lab is the maker; Kodemancer is the product brand.)

## The idea behind the name

A *kodemancer* is a master of code in the way a wizard is a master of forces: someone who commands
powerful, unpredictable agents and bends them to deliver exactly what was asked. The magic is not
chaos; it is discipline. Every spell is checked before it is cast. Power under control, and proof
of what was done.

## Who it is for

Professional developers and tech leads who want to delegate real work to AI and stay in control.
They are skeptical, experienced, and tired of tools that promise magic and deliver mess. They
choose their tools for quality and they notice craft.

## Personality

- **Masterful, not mystical.** Confident expertise. The calm of someone who knows the result is
  verified.
- **Precise.** Engineering rigor; every element earns its place.
- **Premium and quiet.** Luxury through restraint and detail, never through noise.
- **Trustworthy.** Proof, receipts, accountability. Nothing hidden.
- **A spark of wonder.** There is real magic in watching agents build; let a small, controlled
  part of the identity carry that feeling.

## Where it lives (constraints the identity must meet)

- A native **Windows 11** app (WinUI 3, Fluent Design, Mica and acrylic materials, light and dark
  themes). The identity must feel at home next to Windows, not like a web app.
- App icon: must read clearly at **16, 24, 32, 48 and 256 px**, on the taskbar, Start menu and
  title bar, on light and dark backgrounds.
- Mark must work in **one flat color** (monochrome) as well as in full color.
- Wordmark "Kodemancer" for the site (kodemancer.tmdevlab.com), installer and about screen, and a
  lockup with "A TM Dev Lab solution".
- Dark mode is the primary context (developers live in it), but light mode must be equally
  polished.

## Benchmarks for the level of craft

The bar is set by the most design-led software brands: Linear, Arc, Raycast, Vercel, Figma,
Things. Kodemancer should sit clearly above every coding tool on the market in visual quality.

## What to avoid

- Fantasy and game clichés: wizard hats, wands, crystal balls, spell books, hooded figures,
  dragons, medieval or RPG styling.
- Generic AI clichés: sparkle-star icons, neural network nodes, robot faces, brain symbols,
  glowing purple-blue gradients used as decoration.
- Hacker clichés: green-on-black matrix code, skulls, terminal screens as the logo.
- Excessive detail, glow, 3D bevels or effects that break at small sizes.
- Anything that resembles an existing product's logo.

## Deliverables requested

1. Logo: symbol (mark), wordmark, horizontal and stacked lockups, TM Dev Lab endorsement lockup.
2. App icon for Windows at the sizes above, light and dark.
3. Color system: a core palette (brand color plus neutrals) and semantic colors for success,
   warning, error and info, each tested in light and dark, with text contrast of at least 4.5:1.
4. Typography: one display face for brand and marketing, and guidance for in-app text (the app
   uses Windows' Segoe UI Variable for native feel; a monospace face for code).
5. Iconography style for in-app icons (compatible with Fluent System Icons).
6. Motion principles: how things appear, confirm and complete (for example, the moment a task is
   proven and integrated).
7. Voice and tone: three to five rules with examples.
8. A short usage guide: clear space, minimum sizes, do and don't.

## Return format

Send back a single folder (or zip) named `kodemancer-identity/` with this layout. Vector is
preferred everywhere; if a piece only exists as an image, use PNG with a transparent background
at the size given.

```
kodemancer-identity/
  board.png                 one overview image of the whole identity (any size, at least 2400 px wide)
  logo/
    mark.svg                symbol only, full color      (or mark.png, 2048x2048, transparent)
    mark-mono.svg           symbol in one flat color     (or PNG, same size)
    wordmark.svg            "Kodemancer" only            (or PNG, 4096 px wide, transparent)
    lockup-horizontal.svg   mark + wordmark side by side
    lockup-stacked.svg      mark above wordmark
    lockup-tmdevlab.svg     lockup + "A TM Dev Lab solution"
    (each lockup also as -dark.svg if the dark-background version differs)
  icon/
    app-icon.png            1024x1024 master, transparent, as it should look on the taskbar
    app-icon-small.png      simplified version for 16-32 px, if the master loses detail
  tokens.json               colors and fonts, in the schema below
  guide.md                  everything else: rationale, typography, iconography, motion,
                            voice and tone, clear space, minimum size, do and don't
                            (PDF is fine if Markdown is not possible)
```

Fonts must be free to embed in a desktop app and a website (SIL Open Font License or similar;
Google Fonts qualifies). Name the exact family and weights. Do not send font files.

`tokens.json` schema (hex colors; every color has a light and a dark value):

```json
{
  "color": {
    "brand":      { "light": "#000000", "dark": "#000000", "use": "primary accent" },
    "background": { "light": "#000000", "dark": "#000000", "use": "app canvas" },
    "surface":    { "light": "#000000", "dark": "#000000", "use": "cards, panes" },
    "border":     { "light": "#000000", "dark": "#000000", "use": "dividers" },
    "text":       { "light": "#000000", "dark": "#000000", "use": "primary text" },
    "textMuted":  { "light": "#000000", "dark": "#000000", "use": "secondary text" },
    "success":    { "light": "#000000", "dark": "#000000", "use": "proven, passed" },
    "warning":    { "light": "#000000", "dark": "#000000", "use": "needs attention" },
    "error":      { "light": "#000000", "dark": "#000000", "use": "failed, rejected" },
    "info":       { "light": "#000000", "dark": "#000000", "use": "neutral notice" }
  },
  "font": {
    "display": { "family": "Name", "weights": [600, 700], "license": "OFL", "use": "brand, site, headings" },
    "mono":    { "family": "Name", "weights": [400, 500], "license": "OFL", "use": "code, receipts" }
  }
}
```

More colors are welcome (for example a secondary accent or a gradient); add them with the same
shape. In-app body text stays Segoe UI Variable, so no body font is needed.
