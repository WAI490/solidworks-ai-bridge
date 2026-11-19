# SolidWorks AI Chat — Design System (adapted)

Generated with the **ui-ux-pro-max** skill (design-system + color + ux domain
searches, 2026-11-20), then adapted to the one constraint that outranks the
generic recommendations: this UI lives **inside SolidWorks' light task pane**
and must read as a native part of that host. The skill's first palette
(teal #0D9488 + orange CTA) was rejected on fit; the color-domain result
"Professional navy + blue CTA" was adopted instead — it sits in the same blue
family as SolidWorks' own accent (#005EB8).

## Tokens

| Role | Value | Used for |
|---|---|---|
| Primary / navy | `#0F172A` | Title band background, group header text |
| On primary | `#F8FAFC` | Title band text |
| Accent / CTA | `#0369A1` | Send button, AI badge, user-message color |
| Accent hover | `#075985` | Send hover |
| Accent border/pressed | `#0C4A6E` | Send border / pressed |
| Background | `#F8FAFC` | Pane background |
| Foreground | `#020617` | Body text |
| Card | `#FFFFFF` | Conversation surface, secondary buttons |
| Muted surface | `#E8ECF1` | Group header bars, button hover |
| Muted foreground | `#475569` | Status text, tool traces, hints (7.5:1 on bg) |
| Border | `#CBD5E1` | Secondary button borders |
| Destructive | `#DC2626` | Errors, error status dot |
| Status: ready | `#16A34A` | Status dot |
| Status: busy | `#D97706` | Status dot while thinking |
| Status: idle | `#94A3B8` | Status dot |

## Typography

Segoe UI throughout (the native Windows / SolidWorks UI font — the skill's
web font pairings do not apply to a WinForms pane). Title 10pt bold,
group headers 8.5pt bold, labels/body 9pt, chat 9.5pt, hint 8pt.
No UI text in emoji; the only glyphs are ● (status) and ▾ (rollout headers).

## UX rules applied (skill priorities 1, 2, 6, 8)

- Visible label for every input; never placeholder-only.
- Submit feedback: Send disables and reads "Sending..." while a request is
  in flight; the status line reports Thinking → Ready / Error, and tool
  traces stream as progress for long runs.
- Errors appear next to the work (in the conversation, red) and in the
  status line — never silently.
- Contrast ≥ 4.5:1 for all text (muted foreground is 7.5:1 on the pane bg).
- Layout on a 4px rhythm; form width capped at 640px so a wide task pane
  does not stretch fields; labels AutoSize so text never clips at any DPI.
- Persian (RTL) chat paragraphs render right-to-left and right-aligned;
  Latin paragraphs stay LTR — decided per paragraph from its characters.
