# AI Guardrail Monitor – UI design

Interactive design: https://claude.ai/artifact/71NWXwRfhR8KTsBByPnZwA

This folder holds the source of the five views as Claude Design artboards (`*.dc.html`, layout in `canvas.json`):

| File | View |
| --- | --- |
| `Tray.dc.html` | Tray icon with states, tooltip and menu |
| `Main.dc.html` | Main window – overview |
| `Guardrails.dc.html` | Directories, blocked paths, thresholds |
| `Sessions.dc.html` | Sessions and prompts |
| `Installationen.dc.html` | Installations and scan |

They are the reference for the WPF implementation (change `add-tray-manager`), not shipped code, and do not render stand-alone. All numbers, paths and model names are sample data.
