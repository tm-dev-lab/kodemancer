# Kodemancer — Visual Identity & Usage Guide

**Tagline:** *The coding agent that proves what it delivered.*  
**Endorsement:** *A TM Dev Lab solution.*  
**Primary Platform:** Native Windows 11 (WinUI 3, Fluent Design, Mica & Acrylic)  
**Web:** `kodemancer.tmdevlab.com`

---

## 1. Brand Essence & Rationale

Kodemancer is built for experienced developers and tech leads who want to delegate real engineering work to AI agents without surrendering control. The visual identity translates **power under control** into a quiet, architectural design language worthy of Windows 11's native Fluent Design system.

### The Mark: The Verified Conduit

The Kodemancer symbol is a precision-engineered geometric **K** constructed from three interlocking planes locked to exact `0°`, `90°`, and `45°` axes, separated by deliberate negative-space channels:

1. **The Pillar (Left Vertical Monolith):** Represents the developer's codebase — grounded, protected, and immovable until verification completes.
2. **The Ascending Proof Arm (Upper 45° Beam — Sovereign Teal):** Carries the single controlled spark of wonder. Rising upward and to the right, it evokes both directed agent execution and an architectural verification mark.
3. **The Delivery Arm (Lower 45° Beam):** Completes the letterform and anchors the composition, separated from both the pillar and upper arm by crisp structural channels so the mark reads identically in full color and flat monochrome.

The mark deliberately avoids fantasy clichés (hats, wands, runes), generic AI clichés (four-point sparkles, neural nodes, neon purple-blue gradients), and hacker clichés (terminal green, skulls). Every angle is machined to survive downscaling to `16 × 16 px` on the Windows 11 taskbar.

---

## 2. Logo System & Lockups

All vector logos in `logo/` use outlined SVG paths so typography renders identically across browsers, design tools, and WinUI 3 assets without requiring local font installation.

| File | Background | Primary Use |
| :--- | :--- | :--- |
| `mark.svg` / `mark-dark.svg` | Light / Dark | Standalone brand symbol, avatars, splash badges, favicons |
| `mark-mono.svg` / `mark-mono-dark.svg` | Light / Dark | Single-color embossing, watermarks, monochrome print, CLI headers |
| `wordmark.svg` / `wordmark-dark.svg` | Light / Dark | Editorial mentions, footer signatures where the mark is already present |
| `lockup-horizontal.svg` / `-dark.svg` | Light / Dark | Primary lockup for `kodemancer.tmdevlab.com`, installer header, documentation |
| `lockup-stacked.svg` / `-dark.svg` | Light / Dark | Centered splash screens, social cards, square placements |
| `lockup-tmdevlab.svg` / `-dark.svg` | Light / Dark | Installer, About screen, legal/press headers, partner co-branding |

### Clear Space

Define **`X`** as the width of the mark's left vertical pillar (88 units in the 512-unit master grid).

- Maintain a minimum clear space of **`1.0X`** on all four sides of the standalone mark and all lockups.
- No text, borders, window chrome, or other marks may enter this exclusion zone.

### Minimum Sizes

| Asset | Digital Minimum | Print Minimum |
| :--- | :--- | :--- |
| Standalone Mark (`mark.svg`) | `16 px` height (use `app-icon-small.png` for taskbar) | `5 mm` height |
| Horizontal Lockup | `24 px` mark height (`~135 px` total width) | `8 mm` mark height |
| Stacked Lockup | `48 px` total height | `16 mm` total height |
| TM Dev Lab Endorsement Lockup | `36 px` mark height (so `"A TM Dev Lab solution"` stays ≥ 10 px) | `12 mm` mark height |

### Endorsement Rules (`A TM Dev Lab solution`)

- **Kodemancer** is the product brand and always leads visually.
- `"A TM Dev Lab solution"` sits flush-left beneath `"Kodemancer"` in `textMuted`, at 25% of the wordmark's cap height.
- Never place `"TM Dev Lab"` above `"Kodemancer"`, never color the endorsement in Brand Teal, and never use the endorsement lockup below its minimum size.

---

## 3. Windows 11 App Icon System

The app icon lives inside a native Windows 11 Fluent rounded-square (squircle) obsidian tile (`#18202C` → `#0D1117`) with a subtle `1px` specular inner rim (`rgba(255, 255, 255, 0.15)`). That single-pixel specular edge ensures crisp figure-ground separation on **both** the Windows 11 Dark Taskbar (`#1C1F26`) and Light Taskbar (`#EFF4F9`) without needing separate light/dark `.ico` themes.

- **`icon/app-icon.png` (`1024 × 1024 px`, transparent RGBA):** Master icon for packaging (`.msix` / `.ico` multi-size export for `48`, `64`, `128`, `256 px`), Microsoft Store, Start menu, and About dialog. Includes a subtle ambient shadow and understated upper-right teal sheen.
- **`icon/app-icon-small.png` (`1024 × 1024 px`, transparent RGBA):** Simplified small-size master engineered specifically for **`16 × 16`**, **`24 × 24`**, and **`32 × 32 px`** (title bar, system tray, taskbar). Removes the ambient shadow and subtle sheen, widens the negative-space channels, and increases the K-mark fill ratio from `72%` to `78%` so every stroke lands cleanly on the pixel grid.

When generating the Windows `.ico` / MSIX target-size assets:
- Map **`16`, `20`, `24`, `30`, `32 px`** from `app-icon-small.png`.
- Map **`48`, `64`, `96`, `128`, `256 px`** from `app-icon.png`.

---

## 4. Color System

Dark mode is Kodemancer's primary working environment; light mode is tuned with equal care for daytime sessions and bright Windows 11 Mica themes. Every text, brand, and semantic token is verified against **WCAG 2.1 AA (`≥ 4.5:1`)** on both `background` and `surface`.

### Core & Semantic Palette (`tokens.json`)

| Token | Dark Mode | Light Mode | Dark Contrast (bg / surf) | Light Contrast (bg / surf) | Role |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `brand` | `#2AD1C9` | `#0B6E7D` | `10.04:1` / `9.20:1` | `5.53:1` / `5.93:1` | Primary accent, active conduit, primary CTA |
| `brandHover` | `#56E0D9` | `#085561` | `11.85:1` / `10.86:1` | `7.89:1` / `8.46:1` | Hover / pressed accent state |
| `brandSubtle` | `#112B30` | `#E4F4F6` | — | — | Selected row tint, active agent highlight |
| `background` | `#0D1015` | `#F6F7F9` | — | — | App canvas (WinUI 3 Mica Alt base) |
| `surface` | `#151A22` | `#FFFFFF` | — | — | Cards, task panes, diff containers |
| `surfaceRaised` | `#1D2430` | `#EEF1F5` | — | — | Nested code blocks, sealed receipt panels |
| `border` | `#28313F` | `#D5DCE5` | — | — | 1px structural dividers & pane strokes |
| `text` | `#EDF2F7` | `#111822` | `16.92:1` / `15.50:1` | `16.64:1` / `17.83:1` | Primary text |
| `textMuted` | `#8F9CB0` | `#4A5668` | `6.85:1` / `6.28:1` | `6.94:1` / `7.44:1` | Secondary labels, timestamps, metadata |
| `success` | `#3DD68C` | `#13733E` | `10.16:1` / `9.31:1` | `5.52:1` / `5.92:1` | Proven, tests passed, reviewer approved |
| `warning` | `#F2B249` | `#9A5504` | `10.20:1` / `9.35:1` | `5.33:1` / `5.71:1` | Needs attention, pending human review |
| `error` | `#F76E7C` | `#C2273A` | `6.78:1` / `6.22:1` | `5.37:1` / `5.76:1` | Failed test, rejected diff, blocked merge |
| `info` | `#6CA8FF` | `#1D5BBF` | `7.88:1` / `7.22:1` | `5.93:1` / `6.36:1` | Neutral status notice, agent telemetry |

### Windows 11 Mica & Acrylic Guidance

- Let the outer window shell use WinUI 3 **Mica Alt** tinted toward `background` (`#0D1015` dark / `#F6F7F9` light) so the desktop wallpaper softly grounds the app without hurting code legibility.
- Keep code editors, diff views, and proof receipts on opaque `surface` (`#151A22` / `#FFFFFF`) or `surfaceRaised` (`#1D2430` / `#EEF1F5`) panels. Reserve **Acrylic** strictly for transient flyouts, command palettes, and context menus.
- Use `brand` sparingly — at most one primary button or active conduit indicator per viewport. The restraint is what makes the teal feel like a controlled spark rather than decoration.

---

## 5. Typography

All brand and code fonts are free to embed in both desktop applications and websites under the **SIL Open Font License 1.1 (OFL)** via Google Fonts.

| Role | Family | Weights | License | Use |
| :--- | :--- | :--- | :--- | :--- |
| **Display** | `Space Grotesk` | `500`, `600`, `700` | SIL OFL 1.1 | Wordmark, `kodemancer.tmdevlab.com` headlines, installer, empty-state headers |
| **Monospace** | `JetBrains Mono` | `400`, `500` | SIL OFL 1.1 | Code diffs, terminal/test output, SHA-256 receipt hashes, numeric counters |
| **In-App Body** | `Segoe UI Variable` | `400`, `500`, `600` | Windows 11 Native | All WinUI 3 chrome, navigation, dialogs, settings, descriptions |

### Type Scale & Tracking Rules

- **Marketing Hero (`Space Grotesk` 700):** `44–56 px`, line-height `1.08`, tracking `-0.03em`.
- **Section Heading (`Space Grotesk` 600):** `24–32 px`, line-height `1.2`, tracking `-0.02em`.
- **In-App Task Title (`Segoe UI Variable Display` 600):** `18–20 px`, line-height `1.3`.
- **In-App Body (`Segoe UI Variable Text` 400):** `14 px`, line-height `1.45`.
- **Code & Receipts (`JetBrains Mono` 400/500):** `12.5–13 px`, line-height `1.5`, `font-variant-numeric: tabular-nums` enabled for all test counts, durations, and diff line counts.

---

## 6. Iconography Style

Kodemancer uses **Fluent System Icons (Regular)** for all standard Windows UI actions (navigation, file tree, settings, search, window controls) so the app feels immediately native. Custom domain glyphs (such as **Proof Seal**, **Receipt**, **Verification Gate**, **Diff**, **Agent Run**, and **Revert**) follow strict Fluent parity:

- **Grid:** `20 × 20 px` primary artboard (`16 × 16 px` compact variant for dense tree rows), `2 px` optical live-area padding.
- **Stroke:** `1.5 px` uniform stroke weight, `round` line caps, `round` or `2 px` rounded line joins.
- **Color Treatment:** Monochrome `text` / `textMuted` by default. Reserve **duotone accent** (structural lines in `text`, a single active/verified stroke in `brand` or `success`) strictly for primary state indicators like a sealed proof or active verification gate. Never use filled gradients or drop shadows on UI icons.

---

## 7. Motion Principles

Kodemancer's motion language is **Mechanical Calm** — modeled on precision instruments and WinUI 3 Fluent physics. Motion communicates state transitions and verification certainty; it never entertains or delays a developer.

- **Easing Curves:**
  - *Enter / Confirm (Fluent Decelerate):* `cubic-bezier(0.1, 0.9, 0.2, 1.0)`
  - *Exit / Dismiss (Fluent Accelerate):* `cubic-bezier(0.7, 0.0, 1.0, 0.5)`
  - *Zero spring overshoot or bounce.*
- **Appearing (`180 ms`):** New agent tasks, diff cards, and flyouts fade in (`opacity 0 → 1`) with a subtle `6 px` vertical translation. No scaling pop-ins.
- **Confirming (`240 ms`):** When tests execute or the independent reviewer completes a check, status rows resolve sequentially (`40 ms` stagger) from `textMuted` to `success` (`#3DD68C` / `#13733E`) with a crisp stroke-draw on the checkmark.
- **The Proof & Integration Moment (`320 ms` — Signature Moment):** When all tests pass and the independent reviewer approves a task:
  1. A single `1 px` top-edge hairline across the receipt card performs one controlled left-to-right **Brand Teal → Success Emerald** sweep (`320 ms`).
  2. The `PROVEN` badge locks into place and the SHA-256 receipt hash settles cleanly (`tabular-nums`, no slot-machine scramble).
  3. Clicking **Integrate** slides the card's border to neutral and logs the receipt to the project ledger in `200 ms`.
- **Accessibility:** Honor Windows' `UISettings.AnimationsEnabled` (`prefers-reduced-motion: reduce`): replace all translations and sweeps with instant `100 ms` opacity cross-fades.

---

## 8. Voice and Tone

Kodemancer speaks like a principal engineer handing over a verified pull request: calm, specific, accountable, and respectful of the reader's time.

1. **Lead with proof, never promises.** State what was tested, checked, and verified instead of claiming intelligence or magic.
   - *Do:* `"42 of 42 tests passed. Independent review approved with 0 blockers. Receipt #418 sealed."`
   - *Don't:* `"Magic! Our AI worked hard and built something awesome for you!"`
2. **Name the exact state and the next control.** Never hide failures behind vague reassurance; show what failed and give the developer the lever.
   - *Do:* `"Integration blocked: 2 tests failed in RetryPolicyTests.cs. Inspect diff or revert task."`
   - *Don't:* `"Oops! Something went wrong while running your task. Please try again."`
3. **Stay quiet when everything works.** Brevity is respect. Eliminate filler, exclamation points, and celebratory confetti copy.
   - *Do:* `"Integrated to main. 3 files changed (+84 / -19). Receipt saved."`
   - *Don't:* `"Woohoo! You're all set! Your changes are now live in your repository!"`
4. **Use precise engineering nouns.** Say *task*, *diff*, *test suite*, *reviewer*, *receipt*, and *integrate* — never *spells*, *potions*, *summon*, or *enchant*.
   - *Do:* `"Delegate task to agent"` / `"Inspect proof receipt"`
   - *Don't:* `"Cast a new coding spell"` / `"Summon your wizard"`

---

## 9. Usage Guide: Do and Don't

### Do
- Use the **Dark** lockups (`-dark.svg`) on `#0D1015`–`#1D2430` dark surfaces and **Light** lockups on `#F6F7F9`–`#FFFFFF` light surfaces.
- Use `mark-mono.svg` / `mark-mono-dark.svg` whenever color printing, engraving, or low-contrast contexts require a single flat ink.
- Keep `Segoe UI Variable` for all native Windows 11 in-app UI copy; reserve `Space Grotesk` for brand/marketing surfaces and `JetBrains Mono` for code and receipts.
- Maintain at least `4.5:1` text contrast across every custom theme extension or web component.

### Don't
- **Don't** recolor the ascending proof arm in gradients, rainbow hues, or purple-blue AI glows.
- **Don't** add drop shadows, outer glows, 3D bevels, or outlines to the vector mark or wordmark.
- **Don't** stretch, rotate, skew, or close the negative-space channels between the mark's three geometric planes.
- **Don't** place the full-color light lockup on a dark background (or vice versa), or place the logo over busy photography/code screenshots without a solid dark/light surface plate.
- **Don't** pair the mark with fantasy, wizard, sparkle-star, brain, robot, or matrix-code imagery anywhere in marketing or product UI.
