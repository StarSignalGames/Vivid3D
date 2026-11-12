"use strict";
var __createBinding = (this && this.__createBinding) || (Object.create ? (function(o, m, k, k2) {
    if (k2 === undefined) k2 = k;
    var desc = Object.getOwnPropertyDescriptor(m, k);
    if (!desc || ("get" in desc ? !m.__esModule : desc.writable || desc.configurable)) {
      desc = { enumerable: true, get: function() { return m[k]; } };
    }
    Object.defineProperty(o, k2, desc);
}) : (function(o, m, k, k2) {
    if (k2 === undefined) k2 = k;
    o[k2] = m[k];
}));
var __setModuleDefault = (this && this.__setModuleDefault) || (Object.create ? (function(o, v) {
    Object.defineProperty(o, "default", { enumerable: true, value: v });
}) : function(o, v) {
    o["default"] = v;
});
var __importStar = (this && this.__importStar) || (function () {
    var ownKeys = function(o) {
        ownKeys = Object.getOwnPropertyNames || function (o) {
            var ar = [];
            for (var k in o) if (Object.prototype.hasOwnProperty.call(o, k)) ar[ar.length] = k;
            return ar;
        };
        return ownKeys(o);
    };
    return function (mod) {
        if (mod && mod.__esModule) return mod;
        var result = {};
        if (mod != null) for (var k = ownKeys(mod), i = 0; i < k.length; i++) if (k[i] !== "default") __createBinding(result, mod, k[i]);
        __setModuleDefault(result, mod);
        return result;
    };
})();
Object.defineProperty(exports, "__esModule", { value: true });
exports.activate = activate;
exports.deactivate = deactivate;
const fs = __importStar(require("fs"));
const path = __importStar(require("path"));
const vscode = __importStar(require("vscode"));
const node_1 = require("vscode-languageclient/node");
let client;
function resolveRid() {
    const plat = process.platform;
    const arch = process.arch;
    if (plat === "win32")
        return arch === "arm64" ? "win-arm64" : "win-x64";
    if (plat === "darwin")
        return arch === "arm64" ? "osx-arm64" : "osx-x64";
    if (plat === "linux")
        return arch === "arm64" ? "linux-arm64" : "linux-x64";
    return "win-x64";
}
function resolveServerPath(context) {
    const configured = vscode.workspace
        .getConfiguration("resonance")
        .get("lsp.path")
        ?.trim();
    if (configured && fs.existsSync(configured))
        return configured;
    const rid = resolveRid();
    const exeName = process.platform === "win32" ? "ResonanceLsp.exe" : "ResonanceLsp";
    const bundled = path.join(context.extensionPath, "server", rid, exeName);
    if (fs.existsSync(bundled))
        return bundled;
    // Dev fallback: run from sibling ResonanceLsp build output via `dotnet`
    const devDll = path.join(context.extensionPath, "..", "ResonanceLsp", "bin", "Debug", "net11.0", "ResonanceLsp.dll");
    if (fs.existsSync(devDll))
        return devDll;
    throw new Error(`ResonanceLsp not found for ${rid}. Run pack.ps1 or set resonance.lsp.path.`);
}
async function activate(context) {
    let serverPath;
    try {
        serverPath = resolveServerPath(context);
    }
    catch (err) {
        void vscode.window.showErrorMessage(String(err));
        return;
    }
    const extraMods = vscode.workspace.getConfiguration("resonance").get("mods.extraPaths") ??
        [];
    const isDll = serverPath.toLowerCase().endsWith(".dll");
    const serverOptions = isDll
        ? {
            run: { command: "dotnet", args: [serverPath], transport: node_1.TransportKind.stdio },
            debug: { command: "dotnet", args: [serverPath], transport: node_1.TransportKind.stdio },
        }
        : {
            run: { command: serverPath, transport: node_1.TransportKind.stdio },
            debug: { command: serverPath, transport: node_1.TransportKind.stdio },
        };
    const clientOptions = {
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
    client = new node_1.LanguageClient("resonanceLang", "ResonanceLang", serverOptions, clientOptions);
    context.subscriptions.push(client);
    await client.start();
    const trace = vscode.workspace
        .getConfiguration("resonance")
        .get("trace.server");
    if (trace && trace !== "off") {
        // Trace enum values are numeric in vscode-languageclient v9; string config is enough via output.
        void vscode.window.showInformationMessage(`ResonanceLang LSP started (trace=${trace}). See Output → ResonanceLang.`);
    }
}
function deactivate() {
    return client?.stop();
}
//# sourceMappingURL=extension.js.map