# Keymap

The app's keyboard map: the approved S11 frame (`mockups/slice/11-keymap.png`) as built, checked by M3-16. The list is
also data (`src/Kodemancer.Presentation/Shell/KeymapText.cs`); `KeymapTests` fails when a binding is missing here.

| Keys | What it does | Where |
| --- | --- | --- |
| `Ctrl+O` | Open project | Every page |
| `Ctrl+1` | Conversation | Every page |
| `Ctrl+2` | Board | Every page |
| `Ctrl+3` | Review | Every page |
| `Ctrl+4` | Needs you: focus the first waiting item | Every page |
| `Ctrl+,` | Settings | Every page |
| `Ctrl+N` | New feature | Every page |
| `F6 / Shift+F6` | Next or previous region: title bar, navigation, page | Every page |
| `Alt+Left` | Back | Every page |
| `Ctrl+Shift+P` | Pause or resume all work (also while a dialog is open) | Every page |
| `Tab / Shift+Tab` | Next or previous element in reading order | Every page |
| `Left / Right` | Card in the previous or next column | Board, focus on a card |
| `Up / Down` | Previous or next card in the column | Board, focus on a card |
| `Home / End` | First or last card | Board, focus on a card |
| `Enter / Space` | Open the card in Review (a card with a review) | Board, focus on a card |
| `Esc` | Close; focus goes back where it was | Panels, flyouts and dialogs |
| `Enter` | Primary action of the focused panel | Panels, flyouts and dialogs |
| `Ctrl+Enter` | Start planning (New feature) | Panels, flyouts and dialogs |
| `Space` | Press the focused button | Panels, flyouts and dialogs |
| `Alt, A` | Allow (a command the AI wants to run) | Access key (hold Alt) |
| `Alt, D` | Don't allow | Access key (hold Alt) |
| `Alt, R` | For this try (in More choices) | Access key (hold Alt) |
| `Alt, W` | Always (in More choices) | Access key (hold Alt) |
| `Alt, N` | New feature (Board) | Access key (hold Alt) |
| `Alt, S` | Settings | Access key (hold Alt) |

## Notes

- While a dialog is open (Autonomous consent, close while running, Create Git repository, name and email), only `Esc`
  and `Ctrl+Shift+P` act; Tab cycles inside the dialog, and focus that would land behind it goes into it. `Esc` is the
  dialog's Cancel (Keep working for the close dialog). Access keys do nothing then: `Alt` shows no key tips and a letter
  acts on nothing behind the dialog.
- `Esc` in a page closes the open part focus is in: the Add AI service form, a "Retry with a note" card (Needs you,
  Board), the host-setup note card; flyouts (New feature, More choices, Raise the limit) close on `Esc` by themselves.
  An open drop-down (the form's Protocol) or menu takes `Esc` first: one `Esc` closes the list, the next one the form.
  Focus goes back to the button that opened the part, or to the first element left in the panel.
- `F6` inside an open flyout or menu does nothing: `Esc` closes it first.
- `Enter` is the primary action where the frames draw one in a text field: the key box (Save key), the limit fields, the
  reply box, the name and email form, the consent dialog. Multi-line note boxes keep `Enter` for a new line.
- Access keys follow S11 where the action still exists after the Simple first frames: S11's "Deny" is "Don't allow",
  "For this run" is "For this try" (in More choices, like "Always").
- Tab order follows reading order. On the Board the cards are visited column by column, top to bottom, whatever order
  they were added in.

## Not bound (for the owner)

- S11 `Ctrl+C`, "Copy the focused command, path or SHA": commands, paths and SHAs are selectable text with a Copy
  button beside them where the frames draw one; `Ctrl+C` copies a selection. No separate binding.
- S11 `Ctrl+Tab`, "Next tab or section, where there are tabs": the one tab pair (Settings, Commands: "Runs without
  asking" and "Never allowed") is a radio group, moved with the arrow keys.
- S11 access keys `O` (Open plan) and `U` (Move up): Open is one button per In line row (a letter would repeat), and
  Move up was dropped by the Simple first frames.
- The navigation's selection indicator (S10 "Navigation selection") is NavigationView's own animation: it follows
  Windows' animation setting, not the app's Reduce motion switch.
