; SolidWorks AI Bridge - Inno Setup script
; Build with build-installer.bat (it stages the payload, packs the MCP
; server + register-mcp helper with PyInstaller, and calls ISCC).
; Produces a single Setup.exe that copies the add-in, registers it with
; RegAsm (which also writes the SolidWorks Addins key via the add-in's
; ComRegisterFunction), registers an uninstaller, and - for each AI app
; the user ticks - registers the SolidWorks MCP server in that app so it
; can drive SolidWorks with the user's own subscription (no API key).

#ifndef AppVersion
  #define AppVersion "1.7.0"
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

[UninstallDelete]
; Remove anything the normal uninstall could not, e.g. MCP server files
; that were locked while an AI app was open, or files created after
; install. Only our own known subfolders are deleted recursively; the
; install folder itself is removed in [Code] only when it is empty, so
; files the user put there themselves are never touched.
Type: filesandordirs; Name: "{app}\McpServer"
Type: filesandordirs; Name: "{app}\GeminiClient"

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
// --- Running-app check --------------------------------------------------
// SolidWorks locks the add-in DLL and each AI app locks the MCP server
// exe it launched (solidworks-mcp.exe); an open app can also rewrite its
// config on exit and restore the entry we remove. So uninstall checks
// for real instead of only reminding: it warns once, naming every
// interfering program that is still running, and - only if the user
// clicks OK - force-closes exactly those programs (End Task) and then
// continues. Cancel aborts the uninstall with nothing closed. Silent
// uninstall never force-closes anything (no consent is possible), it
// just skips the check as before. Gemini CLI runs inside a
// terminal/node, so it has no process name of its own to detect; the
// solidworks-mcp.exe check below catches it indirectly while it holds
// the server open.
function ProcessRunning(ExeName: String): Boolean;
var
  ResultCode: Integer;
  TempFile: String;
  Output: AnsiString;
begin
  Result := False;
  TempFile := ExpandConstant('{tmp}\swai-tasklist.txt');
  if Exec(ExpandConstant('{cmd}'),
       '/C tasklist /FI "IMAGENAME eq ' + ExeName + '" /NH > "' +
         TempFile + '" 2>nul',
       '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
  begin
    if LoadStringFromFile(TempFile, Output) then
      Result := Pos(Lowercase(ExeName), Lowercase(String(Output))) > 0;
    DeleteFile(TempFile);
  end;
end;

// Fills Names/Images with the interfering programs that are running
// right now and returns how many there are. Only programs in this list
// are ever force-closed; nothing else is touched.
function CollectRunningApps(var Names, Images: TArrayOfString): Integer;
begin
  SetArrayLength(Names, 0);
  SetArrayLength(Images, 0);
  if ProcessRunning('SLDWORKS.exe') then
  begin
    SetArrayLength(Names, GetArrayLength(Names) + 1);
    SetArrayLength(Images, GetArrayLength(Images) + 1);
    Names[GetArrayLength(Names) - 1] := 'SolidWorks';
    Images[GetArrayLength(Images) - 1] := 'SLDWORKS.exe';
  end;
  if ProcessRunning('Claude.exe') then
  begin
    SetArrayLength(Names, GetArrayLength(Names) + 1);
    SetArrayLength(Images, GetArrayLength(Images) + 1);
    Names[GetArrayLength(Names) - 1] := 'Claude Desktop';
    Images[GetArrayLength(Images) - 1] := 'Claude.exe';
  end;
  if ProcessRunning('ChatGPT.exe') then
  begin
    SetArrayLength(Names, GetArrayLength(Names) + 1);
    SetArrayLength(Images, GetArrayLength(Images) + 1);
    Names[GetArrayLength(Names) - 1] := 'ChatGPT desktop';
    Images[GetArrayLength(Images) - 1] := 'ChatGPT.exe';
  end;
  if ProcessRunning('Codex.exe') then
  begin
    SetArrayLength(Names, GetArrayLength(Names) + 1);
    SetArrayLength(Images, GetArrayLength(Images) + 1);
    Names[GetArrayLength(Names) - 1] := 'Codex';
    Images[GetArrayLength(Images) - 1] := 'Codex.exe';
  end;
  if ProcessRunning('Cursor.exe') then
  begin
    SetArrayLength(Names, GetArrayLength(Names) + 1);
    SetArrayLength(Images, GetArrayLength(Images) + 1);
    Names[GetArrayLength(Names) - 1] := 'Cursor';
    Images[GetArrayLength(Images) - 1] := 'Cursor.exe';
  end;
  if ProcessRunning('Code.exe') then
  begin
    SetArrayLength(Names, GetArrayLength(Names) + 1);
    SetArrayLength(Images, GetArrayLength(Images) + 1);
    Names[GetArrayLength(Names) - 1] := 'VS Code';
    Images[GetArrayLength(Images) - 1] := 'Code.exe';
  end;
  if ProcessRunning('solidworks-mcp.exe') then
  begin
    SetArrayLength(Names, GetArrayLength(Names) + 1);
    SetArrayLength(Images, GetArrayLength(Images) + 1);
    Names[GetArrayLength(Names) - 1] := 'SolidWorks MCP server';
    Images[GetArrayLength(Images) - 1] := 'solidworks-mcp.exe';
  end;
  if ProcessRunning('register-mcp.exe') then
  begin
    SetArrayLength(Names, GetArrayLength(Names) + 1);
    SetArrayLength(Images, GetArrayLength(Images) + 1);
    Names[GetArrayLength(Names) - 1] := 'SolidWorks MCP registration helper';
    Images[GetArrayLength(Images) - 1] := 'register-mcp.exe';
  end;
  Result := GetArrayLength(Names);
end;

function AppListText(Names: TArrayOfString): String;
var
  I: Integer;
begin
  Result := '';
  for I := 0 to GetArrayLength(Names) - 1 do
    Result := Result + '  - ' + Names[I] + Chr(13) + Chr(10);
end;

// Force-close one process image (End Task). Only ever called for the
// detected interfering programs above, after the user clicked OK.
procedure ForceClose(ExeName: String);
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{cmd}'),
    '/C taskkill /F /IM "' + ExeName + '" >nul 2>nul',
    '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

function InitializeUninstall: Boolean;
var
  Names, Images: TArrayOfString;
  Count, I: Integer;
begin
  Result := True;
  if UninstallSilent then
    Exit;
  Count := CollectRunningApps(Names, Images);
  if Count = 0 then
    Exit;
  if MsgBox('These programs are still running and will lock files ' +
      'during uninstall:' + Chr(13) + Chr(10) + Chr(13) + Chr(10) + AppListText(Names) +
      Chr(13) + Chr(10) +
      'Click OK and they will be force-closed (End Task) so the ' +
      'uninstall can continue. Any unsaved work in them will be ' +
      'lost, especially in SolidWorks.' + Chr(13) + Chr(10) + Chr(13) + Chr(10) +
      'Click Cancel to stop the uninstall; nothing will be closed.',
      mbConfirmation, MB_OKCANCEL) <> IDOK then
  begin
    Result := False;
    Exit;
  end;
  for I := 0 to Count - 1 do
    ForceClose(Images[I]);
  Sleep(1500);
  Count := CollectRunningApps(Names, Images);
  if Count > 0 then
  begin
    MsgBox('These programs could not be closed, so the uninstall ' +
      'has been stopped and nothing was removed:' + Chr(13) + Chr(10) + Chr(13) + Chr(10) +
      AppListText(Names) + Chr(13) + Chr(10) +
      'Close them yourself, then run the uninstaller again.',
      mbError, MB_OK);
    Result := False;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
  ExePath: String;
  AppDir: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    ExePath := ExpandConstant('{app}\McpServer\solidworks-mcp.exe');
    if FileExists(ExpandConstant('{app}\McpServer\register-mcp.exe')) then
      Exec(
        ExpandConstant('{app}\McpServer\register-mcp.exe'),
        'uninstall --exe "' + ExePath + '" --apps claude,codex,cursor,vscode,gemini',
        '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end
  else if CurUninstallStep = usPostUninstall then
  begin
    // [UninstallDelete] already removed our McpServer/GeminiClient
    // subfolders. Remove the install folder itself only if nothing is
    // left in it; if a file is still locked (or the user kept files
    // there), say so clearly instead of failing silently.
    AppDir := ExpandConstant('{app}');
    if DirExists(AppDir) then
    begin
      DelTree(AppDir + '\McpServer', True, True, True);
      DelTree(AppDir + '\GeminiClient', True, True, True);
      RemoveDir(AppDir);
      if DirExists(AppDir) and not UninstallSilent then
        MsgBox('Uninstall finished, but this folder could not be ' +
          'removed completely:' + Chr(13) + Chr(10) + Chr(13) + Chr(10) + '  ' + AppDir +
          Chr(13) + Chr(10) + Chr(13) + Chr(10) +
          'A file in it is probably still locked by a running ' +
          'program, or it contains files you added yourself. Close ' +
          'SolidWorks and your AI apps, then delete the folder ' +
          'manually.',
          mbInformation, MB_OK);
    end;
  end;
end;
