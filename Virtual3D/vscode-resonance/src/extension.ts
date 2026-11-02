import * as fs from "fs";
import * as path from "path";
import * as vscode from "vscode";
import {
  LanguageClient,
  LanguageClientOptions,
  ServerOptions,
  TransportKind,
} from "vscode-languageclient/node";

let client: LanguageClient | undefined;

function resolveRid(): string {
  const plat = process.platform;
  const arch = process.arch;
  if (plat === "win32") return arch === "arm64" ? "win-arm64" : "win-x64";
  if (plat === "darwin") return arch === "arm64" ? "osx-arm64" : "osx-x64";
  if (plat === "linux") return arch === "arm64" ? "linux-arm64" : "linux-x64";
  return "win-x64";
}

function resolveServerPath(context: vscode.ExtensionContext): string {
  const configured = vscode.workspace
    .getConfiguration("resonance")
    .get<string>("lsp.path")
    ?.trim();
  if (configured && fs.existsSync(configured)) return configured;

  const rid = resolveRid();
  const exeName = process.platform === "win32" ? "ResonanceLsp.exe" : "ResonanceLsp";
  const bundled = path.join(context.extensionPath, "server", rid, exeName);
  if (fs.existsSync(bundled)) return bundled;

  // Dev fallback: run from sibling ResonanceLsp build output via `dotnet`
  const devDll = path.join(
    context.extensionPath,
    "..",
    "ResonanceLsp",
    "bin",
    "Debug",
    "net11.0",
    "ResonanceLsp.dll"
  );
  if (fs.existsSync(devDll)) return devDll;

  throw new Error(
    `ResonanceLsp not found for ${rid}. Run pack.ps1 or set resonance.lsp.path.`
  );
}

export async function activate(context: vscode.ExtensionContext): Promise<void> {
  let serverPath: string;
  try {
    serverPath = resolveServerPath(context);
  } catch (err) {
    void vscode.window.showErrorMessage(String(err));
    return;
  }

  const extraMods =
    vscode.workspace.getConfiguration("resonance").get<string[]>("mods.extraPaths") ??
    [];

  const isDll = serverPath.toLowerCase().endsWith(".dll");
  const serverOptions: ServerOptions = isDll
    ? {
        run: { command: "dotnet", args: [serverPath], transport: TransportKind.stdio },
        debug: { command: "dotnet", args: [serverPath], transport: TransportKind.stdio },
      }
    : {
        run: { command: serverPath, transport: TransportKind.stdio },
        debug: { command: serverPath, transport: TransportKind.stdio },
      };

  const clientOptions: LanguageClientOptions = {
    documentSelector: [
      { language: "resonance", scheme: "file" },
      { language: "resonance", scheme: "untitled" },
    ],
    synchronize: {
      fileEvents: vscode.workspace.createFileSystemWatcher("**/*.{rl,mod,editormod}"),
    },
    initializationOptions: {
      extraMods,
    },
    outputChannelName: "ResonanceLang",
  };

  client = new LanguageClient(
    "resonanceLang",
    "ResonanceLang",
    serverOptions,
    clientOptions
  );

  context.subscriptions.push(client);
  await client.start();

  const trace = vscode.workspace
    .getConfiguration("resonance")
    .get<string>("trace.server");
  if (trace && trace !== "off") {
    // Trace enum values are numeric in vscode-languageclient v9; string config is enough via output.
    void vscode.window.showInformationMessage(
      `ResonanceLang LSP started (trace=${trace}). See Output → ResonanceLang.`
    );
  }
}

export function deactivate(): Thenable<void> | undefined {
  return client?.stop();
}
