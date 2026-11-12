# ResonanceLang for VS Code / Cursor

Syntax highlighting, Problems-panel linting, completions, hover, outline, and go-to-definition for Resonance (`.rl`, `.mod`, `.editormod`).

The language server reuses `ResonanceRT` / `RlReflect.Analyze` (same stack as the Virtual3D ResonanceScript editor).

## Install

1. Build a VSIX (from a machine with .NET 11 + Node.js):

```powershell
powershell -NoProfile -File C:\GameProjects\Virtual3D\vscode-resonance\pack.ps1
```

Windows-only (faster):

```powershell
powershell -NoProfile -File C:\GameProjects\Virtual3D\vscode-resonance\pack.ps1 -WinOnly
```

2. In VS Code or Cursor: **Extensions → … → Install from VSIX…** and pick `resonance-lang-0.1.0.vsix`.

## Workspace tips

- Open your game / Virtual3D folder so the server can find `mods/` (and nested project mods).
- Optional setting `resonance.mods.extraPaths`: array of absolute mods directories.
- Override the server binary with `resonance.lsp.path` (absolute path to `ResonanceLsp.exe` or `ResonanceLsp.dll`).

## Dev (without packing)

1. `dotnet build ..\ResonanceLsp\ResonanceLsp.csproj`
2. `npm install && npm run compile` in this folder
3. Launch the extension against the workspace (or set `resonance.lsp.path` to the Debug `ResonanceLsp.dll` and ensure `dotnet` is on PATH)

## Features

| Feature | Notes |
|---|---|
| Diagnostics | Parse + semantic via `Resonance.Analyze` |
| Completions | `RlReflect.GetCompletions` (+ host bridge when available) |
| Hover | Class / enum / member summary |
| Outline | Document symbols from `OutlineSymbols` |
| Go to definition | Same buffer + workspace `.rl`/`.mod` search |
