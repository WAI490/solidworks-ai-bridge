; SolidWorks AI Bridge - Inno Setup script
; Build with build-installer.bat (it stages the payload, packs the MCP
; server + register-mcp helper with PyInstaller, and calls ISCC).
; Produces a single Setup.exe that copies the add-in, registers it with
; RegAsm (which also writes the SolidWorks Addins key via the add-in's
; ComRegisterFunction), registers an uninstaller, and - for each AI app
; the user ticks - registers the SolidWorks MCP server in that app so it
; can drive SolidWorks with the user's own subscription (no API key).

#ifndef AppVersion
  #define AppVersion "1.6.0"
#endif

[Setup]
AppId={{5A8B3C2D-1E4F-4A6B-9C7D-2E3F4A5B6C7D}
AppName=SolidWorks AI Bridge
AppVersion={#AppVersion}
AppPublisher=WAI490
AppPublisherURL=https://github.com/WAI490/solidworks-ai-bridge
DefaultDirName={autopf}\SolidWorks AI Bridge
DefaultGroupName=SolidWorks AI Bridge
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
OutputDir=Output
OutputBaseFilename=SolidWorksAIBridge-Setup-v{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
SetupIconFile=app.ico
UninstallDisplayIcon={app}\app.ico
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayName=SolidWorks AI Bridge
CloseApplications=yes
RestartApplications=no

[Tasks]
; One checkbox per AI app, shown only when that app is detected on this
; PC (Check functions in [Code] below). All ticked by default; the user
; can untick any of them. Registration itself is done by register-mcp.exe
; in [Run], as the original (non-elevated) user.
Name: "mcp"; Description: "Register the SolidWorks MCP server in my AI apps (use my own subscription, no API key):"; Flags: checkedonce
Name: "mcp\claude"; Description: "Claude Desktop"; Check: ClaudeDetected
Name: "mcp\codex"; Description: "ChatGPT desktop app / Codex"; Check: CodexDetected
Name: "mcp\gemini"; Description: "Gemini CLI"; Check: GeminiDetected
Name: "mcp\cursor"; Description: "Cursor"; Check: CursorDetected
Name: "mcp\vscode"; Description: "VS Code"; Check: VSCodeDetected

[Files]
; The add-in and its interop assemblies (staged by build-installer.bat)
Source: "payload\SolidWorksAIAddin.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "payload\SolidWorksAIAddin.png"; DestDir: "{app}"; Flags: ignoreversion
Source: "payload\SolidWorks.Interop.sldworks.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "payload\SolidWorks.Interop.swconst.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "payload\SolidWorks.Interop.swpublished.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "payload\icon*.png"; DestDir: "{app}"; Flags: ignoreversion
; MCP server exe (PyInstaller onedir: exe + _internal folder) and the
; registration helper, both staged into payload\ by build-installer.bat.
; The exe lands at {app}\McpServer\solidworks-mcp.exe - the exact path
; register-mcp.exe writes into each AI app's config.
Source: "payload\solidworks-mcp\*"; DestDir: "{app}\McpServer"; Flags: ignoreversion recursesubdirs
Source: "payload\register-mcp.exe"; DestDir: "{app}\McpServer"; Flags: ignoreversion
; Optional pieces for MCP / Gemini CLI users
Source: "..\McpServer\*"; DestDir: "{app}\McpServer"; Flags: ignoreversion recursesubdirs; Excludes: "__pycache__"
Source: "..\GeminiClient\*"; DestDir: "{app}\GeminiClient"; Flags: ignoreversion recursesubdirs; Excludes: "__pycache__"
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README-fa.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "app.ico"; DestDir: "{app}"; Flags: ignoreversion

[Registry]
; Per-user "load at startup" flag, so SolidWorks loads the add-in on
; every start (the Start Up tick in Tools > Add-ins) without the user
; having to re-enable it each session.
Root: HKCU; Subkey: "Software\SolidWorks\AddInsStartup"; ValueType: dword; \
  ValueName: "{{5A8B3C2D-1E4F-4A6B-9C7D-2E3F4A5B6C7D}"; ValueData: 1; Flags: uninsdeletevalue

[Run]
; Register the add-in (COM + SolidWorks Addins key). RegAsm ships with
; the .NET Framework, which SolidWorks itself already requires.
Filename: "{win}\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe"; \
  Parameters: "/codebase ""{app}\SolidWorksAIAddin.dll"""; \
  StatusMsg: "Registering the SolidWorks add-in..."; \
  Flags: runhidden waituntilterminated
; Both Add-ins ticks on by default: the Start Up tick is the per-user
; AddInsStartup flag, and SolidWorks then loads the add-in at launch so
; the Active tick is on too. [Registry] above writes it in Setup's
; (elevated) HKCU; this repeats it as the original user, whose HKCU is
; the one SolidWorks actually reads when a different admin account was
; used for elevation.
Filename: "{sys}\reg.exe"; \
  Parameters: "add ""HKCU\Software\SolidWorks\AddInsStartup"" /v ""{{5A8B3C2D-1E4F-4A6B-9C7D-2E3F4A5B6C7D}"" /t REG_DWORD /d 1 /f"; \
  StatusMsg: "Enabling the add-in at SolidWorks startup..."; \
  Flags: runhidden waituntilterminated runasoriginaluser
; Register the MCP server in each ticked AI app. runasoriginaluser is
; essential: Setup runs elevated, but the AI apps' config files live in
; the original user's profile (%APPDATA%, %USERPROFILE%). Without it we
; would register into the admin account and the user would see nothing.
; register-mcp.exe never overwrites a malformed config, backs up before
; writing, and its exit code does not fail the install.
Filename: "{app}\McpServer\register-mcp.exe"; \
  Parameters: "install --exe ""{app}\McpServer\solidworks-mcp.exe"" --apps claude"; \
  StatusMsg: "Registering SolidWorks in Claude Desktop..."; \
  Flags: runhidden waituntilterminated runasoriginaluser; Tasks: mcp\claude
Filename: "{app}\McpServer\register-mcp.exe"; \
  Parameters: "install --exe ""{app}\McpServer\solidworks-mcp.exe"" --apps codex"; \
  StatusMsg: "Registering SolidWorks in Codex / ChatGPT desktop..."; \
  Flags: runhidden waituntilterminated runasoriginaluser; Tasks: mcp\codex
Filename: "{app}\McpServer\register-mcp.exe"; \
  Parameters: "install --exe ""{app}\McpServer\solidworks-mcp.exe"" --apps cursor"; \
  StatusMsg: "Registering SolidWorks in Cursor..."; \
  Flags: runhidden waituntilterminated runasoriginaluser; Tasks: mcp\cursor
Filename: "{app}\McpServer\register-mcp.exe"; \
  Parameters: "install --exe ""{app}\McpServer\solidworks-mcp.exe"" --apps vscode"; \
  StatusMsg: "Registering SolidWorks in VS Code..."; \
  Flags: runhidden waituntilterminated runasoriginaluser; Tasks: mcp\vscode
Filename: "{app}\McpServer\register-mcp.exe"; \
  Parameters: "install --exe ""{app}\McpServer\solidworks-mcp.exe"" --apps gemini"; \
  StatusMsg: "Registering SolidWorks in Gemini CLI..."; \
  Flags: runhidden waituntilterminated runasoriginaluser; Tasks: mcp\gemini

[UninstallRun]
; MCP unregistration happens in [Code] CurUninstallStepChanged, because
; the runasoriginaluser flag is not supported in [UninstallRun].
Filename: "{win}\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe"; \
  Parameters: "/unregister ""{app}\SolidWorksAIAddin.dll"""; \
  Flags: runhidden waituntilterminated; RunOnceId: "UnregisterAddin"

[Messages]
FinishedLabel=Setup has installed SolidWorks AI Bridge and enabled it in Tools > Add-ins (both Active and Start Up), so it loads automatically every time SolidWorks opens.%n%nFor the in-SolidWorks chat pane, open the "SolidWorks AI Chat" task pane, pick a provider, paste your API key and Save.%n%nIf you ticked any AI app (Claude Desktop, Codex / ChatGPT desktop, Cursor, VS Code, Gemini CLI), fully close and reopen that app - SolidWorks will appear in its MCP/tools list. SolidWorks must be open for the tools to work.

[Code]
// --- AI app detection for the [Tasks] checkboxes ---------------------
// A task is only shown when the app's config folder exists. Note: these
// checks run in Setup's (elevated) context; when the user elevates with
// their own account (the normal UAC case) the profile is the same one
// register-mcp.exe later writes to via runasoriginaluser.

// True when a Microsoft Store (MSIX) package folder matching the
// pattern exists, e.g. PackageExists('Claude_*'). The package folder
// exists from install time, even before the app first creates its
// config - which is exactly the case plain config-folder checks miss.
function PackageExists(Pattern: String): Boolean;
var
  FindRec: TFindRec;
begin
  Result := FindFirst(ExpandConstant('{localappdata}\Packages\') + Pattern,
                      FindRec);
  if Result then
    FindClose(FindRec);
end;

function ClaudeDetected: Boolean;
begin
  Result := DirExists(ExpandConstant('{userappdata}\Claude'))
    or PackageExists('Claude_*');
end;

function CodexDetected: Boolean;
begin
  // ChatGPT desktop and Codex share ~/.codex/config.toml. Detect the
  // config folder, or either app's Microsoft Store package.
  Result := DirExists(ExpandConstant('{%USERPROFILE}\.codex'))
    or PackageExists('OpenAI.ChatGPT_*')
    or PackageExists('ChatGPT_*')
    or PackageExists('OpenAI.Codex_*')
    or PackageExists('Codex_*');
end;

function CursorDetected: Boolean;
begin
  Result := DirExists(ExpandConstant('{%USERPROFILE}\.cursor'));
end;

function VSCodeDetected: Boolean;
begin
  Result := DirExists(ExpandConstant('{userappdata}\Code\User'));
end;

function GeminiDetected: Boolean;
begin
  Result := DirExists(ExpandConstant('{%USERPROFILE}\.gemini'))
    or DirExists(ExpandConstant('{userappdata}\Gemini'));
end;

// --- MCP unregistration -------------------------------------------------
// Runs at the start of uninstall, while register-mcp.exe still exists.
// ExecAsOriginalUser cannot be called during uninstall (Inno Setup
// runtime error), so plain Exec is used: in the normal case the user
// elevates with their own account and the profile is the same. Only our
// "solidworks" entry is removed, and only if it still points at this
// install's exe. A failure here must never block the uninstall.
function InitializeUninstall: Boolean;
begin
  // If an AI app (or SolidWorks) is still open, it locks the MCP server
  // files and can rewrite its config on exit, restoring the entry we
  // remove. Ask the user to close them first.
  MsgBox('Please fully close SolidWorks and any AI apps you use with it ' +
    '(Claude Desktop, ChatGPT desktop, Cursor, VS Code, Gemini CLI) ' +
    'before continuing, so the MCP registration can be removed cleanly.',
    mbInformation, MB_OK);
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
  ExePath: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    ExePath := ExpandConstant('{app}\McpServer\solidworks-mcp.exe');
    if FileExists(ExpandConstant('{app}\McpServer\register-mcp.exe')) then
      Exec(
        ExpandConstant('{app}\McpServer\register-mcp.exe'),
        'uninstall --exe "' + ExePath + '" --apps claude,codex,cursor,vscode,gemini',
        '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;
end;
