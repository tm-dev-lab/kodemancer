# Embedded fonts: notices for M4

The app embeds two fonts under the SIL Open Font License 1.1 (M3-05). Each one ships next to its licence text in
`src/Kodemancer.App/Assets/Fonts/` and is copied to the app's output beside it. Chrome text uses Segoe UI Variable,
which is part of Windows and is not shipped.

| Font | File | Source | SHA-256 | Size | Copyright |
| --- | --- | --- | --- | --- | --- |
| Space Grotesk (variable, `wght` 300-700) | `SpaceGrotesk.ttf` | google/fonts, `ofl/spacegrotesk/SpaceGrotesk[wght].ttf` | `acad6de1fc93436f5c0f1f4137751ef04f1aea3063e7036535970ffcfbd79f72` | 136,676 B | 2020 The Space Grotesk Project Authors |
| JetBrains Mono (variable, `wght` 100-800) | `JetBrainsMono.ttf` | google/fonts, `ofl/jetbrainsmono/JetBrainsMono[wght].ttf` | `48715a42ec242c21e9f02692891e147d022299a52e48d5e413e1a942193ffeda` | 187,208 B | 2020 The JetBrains Mono Project Authors |

Licence texts: `SpaceGrotesk-OFL.txt`, `JetBrainsMono-OFL.txt` (the full OFL 1.1 with each project's copyright line).

What the OFL asks of us, and how the app meets it:

- **Ship the copyright notice and the licence with the font.** Both `-OFL.txt` files are copied next to the fonts in
  the build output; M4's installer and package keep them there and list them in the app's third-party notices.
- **Do not sell the fonts on their own.** They are only bundled inside the app.
- **Reserved Font Names.** Neither font declares one; the files are unmodified (the renamed file names drop the
  `[wght]` suffix only), so no renaming rule applies.

Repository note: `.gitignore` excludes no font pattern, so both files are committed like any other asset (323,884
bytes in all). The resources name each family after the hash (`#Space Grotesk`, `#JetBrains Mono`); a Linux test
(`AppXamlTests.Fonts_FamilyAfterTheHashIsTheFontsOwnFamily`) reads each file's name table and fails if they drift.
