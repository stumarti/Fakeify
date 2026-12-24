; Fakeify installer — built by GitHub Actions with Inno Setup 6:
;   iscc /DAppVersion=1.0.42 /DDist=..\dist /DWheelFile=fakeify-1.0.42-py3-none-any.whl installer\fakeify.iss
;
; Installs the Windows app, and optionally the command line (added to PATH), the agent server,
; the VS Code extension and the Python package. Works per user without admin rights, or for all users.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef Dist
  #define Dist "..\dist"
#endif
#ifndef WheelFile
  #define WheelFile "fakeify-" + AppVersion + "-py3-none-any.whl"
#endif

#define AppName "Fakeify"
#define AppPublisher "stumarti"
#define AppUrl "https://github.com/stumarti/Fakeify"
#define ManualUrl "https://github.com/stumarti/Fakeify/blob/main/docs/MANUAL.md"

[Setup]
AppId={{6F2B9C34-3E8D-4F7A-9B1C-FA4E1D0C7A55}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
OutputDir={#Dist}
OutputBaseFilename=Fakeify-Setup-{#AppVersion}
SetupIconFile=..\src\Fakeify.App\fakeify.ico
UninstallDisplayIcon={app}\Fakeify.exe
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Per-user install by default (no admin needed); the user can choose "all users" instead.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ChangesEnvironment=yes
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Types]
Name: "full"; Description: "Everything"
Name: "app"; Description: "Just the Windows app"
Name: "custom"; Description: "Choose what to install"; Flags: iscustom

[Components]
Name: "app"; Description: "Fakeify app — paste real data, get fake data"; Types: full app custom; Flags: fixed
Name: "cli"; Description: "Command line (fakeify) — added to PATH"; Types: full
Name: "server"; Description: "Agent server (fakeify-server) — also built into the app"; Types: full
Name: "vscode"; Description: "VS Code extension"; Types: full; Check: VSCodeFound
Name: "python"; Description: "Python package and pytest fixture (pip install --user)"; Types: full; Check: PythonFound

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Shortcuts:"
Name: "addtopath"; Description: "Add the command line and server to &PATH"; GroupDescription: "Command line:"; Components: cli server
Name: "contextmenu"; Description: "Add ""Make a fake copy with Fakeify"" to the right-click menu of PDF, Word, Excel and PowerPoint files"; GroupDescription: "Explorer:"

[Files]
Source: "{#Dist}\Fakeify.exe"; DestDir: "{app}"; Flags: ignoreversion; Components: app
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion; Components: app
Source: "..\docs\MANUAL.md"; DestDir: "{app}\docs"; Flags: ignoreversion; Components: app
Source: "{#Dist}\fakeify-cli-win-x64.exe"; DestDir: "{app}\bin"; DestName: "fakeify.exe"; Flags: ignoreversion; Components: cli
Source: "{#Dist}\fakeify-server-win-x64.exe"; DestDir: "{app}\bin"; DestName: "fakeify-server.exe"; Flags: ignoreversion; Components: server
Source: "{#Dist}\fakeify-vscode-win32-x64-{#AppVersion}.vsix"; DestDir: "{app}\extras"; DestName: "fakeify.vsix"; Flags: ignoreversion; Components: vscode
Source: "{#Dist}\{#WheelFile}"; DestDir: "{app}\extras"; Flags: ignoreversion; Components: python

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\Fakeify.exe"; Comment: "Paste real data, get realistic fake data back"
Name: "{autoprograms}\{#AppName} agent server"; Filename: "{app}\bin\fakeify-server.exe"; Comment: "Run the agent server in a console window"; Components: server
Name: "{autoprograms}\{#AppName} manual"; Filename: "{#ManualUrl}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\Fakeify.exe"; Tasks: desktopicon

[Registry]
; Right-click menu on documents (current user only, removed on uninstall).
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.pdf\shell\Fakeify"; ValueType: string; ValueName: ""; ValueData: "Make a fake copy with Fakeify"; Flags: uninsdeletekey; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.pdf\shell\Fakeify"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\Fakeify.exe"",0"; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.pdf\shell\Fakeify\command"; ValueType: string; ValueName: ""; ValueData: """{app}\Fakeify.exe"" ""%1"""; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.docx\shell\Fakeify"; ValueType: string; ValueName: ""; ValueData: "Make a fake copy with Fakeify"; Flags: uninsdeletekey; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.docx\shell\Fakeify"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\Fakeify.exe"",0"; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.docx\shell\Fakeify\command"; ValueType: string; ValueName: ""; ValueData: """{app}\Fakeify.exe"" ""%1"""; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.xlsx\shell\Fakeify"; ValueType: string; ValueName: ""; ValueData: "Make a fake copy with Fakeify"; Flags: uninsdeletekey; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.xlsx\shell\Fakeify"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\Fakeify.exe"",0"; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.xlsx\shell\Fakeify\command"; ValueType: string; ValueName: ""; ValueData: """{app}\Fakeify.exe"" ""%1"""; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.pptx\shell\Fakeify"; ValueType: string; ValueName: ""; ValueData: "Make a fake copy with Fakeify"; Flags: uninsdeletekey; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.pptx\shell\Fakeify"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\Fakeify.exe"",0"; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.pptx\shell\Fakeify\command"; ValueType: string; ValueName: ""; ValueData: """{app}\Fakeify.exe"" ""%1"""; Tasks: contextmenu

[Run]
Filename: "{cmd}"; Parameters: "/C ""{code:VSCodeCmd}"" --install-extension ""{app}\extras\fakeify.vsix"" --force"; \
  StatusMsg: "Installing the VS Code extension…"; Flags: runhidden waituntilterminated; Components: vscode
Filename: "{code:PythonExe}"; Parameters: "{code:PythonArgs} -m pip install --user --upgrade --disable-pip-version-check ""{app}\extras\{#WheelFile}"""; \
  StatusMsg: "Installing the Python package…"; Flags: runhidden waituntilterminated; Components: python
Filename: "{app}\Fakeify.exe"; Description: "Start Fakeify"; Flags: nowait postinstall skipifsilent
; In-app updates run the installer with /SILENT /RESTARTAPP=1: reopen Fakeify afterwards.
Filename: "{app}\Fakeify.exe"; Flags: nowait; Check: RestartAfterUpdate

[UninstallRun]
Filename: "{cmd}"; Parameters: "/C ""{code:VSCodeCmd}"" --uninstall-extension stumarti.fakeify"; Flags: runhidden; RunOnceId: "vscode"; Components: vscode
Filename: "{code:PythonExe}"; Parameters: "{code:PythonArgs} -m pip uninstall -y fakeify"; Flags: runhidden; RunOnceId: "python"; Components: python

[Code]
var
  VSCodePath, PythonPath, PythonExtraArgs: string;

function RestartAfterUpdate: Boolean;
begin
  Result := ExpandConstant('{param:RESTARTAPP|0}') = '1';
end;

function EnvironmentKeyRoot: Integer;
begin
  if IsAdminInstallMode then Result := HKEY_LOCAL_MACHINE else Result := HKEY_CURRENT_USER;
end;

function EnvironmentKey: string;
begin
  if IsAdminInstallMode then
    Result := 'SYSTEM\CurrentControlSet\Control\Session Manager\Environment'
  else
    Result := 'Environment';
end;

function FindOnPath(const FileName: string): string;
var
  PathValue, Dir: string;
  P: Integer;
begin
  Result := '';
  PathValue := GetEnv('PATH') + ';';
  while Length(PathValue) > 0 do
  begin
    P := Pos(';', PathValue);
    Dir := Trim(Copy(PathValue, 1, P - 1));
    Delete(PathValue, 1, P);
    if (Dir <> '') and FileExists(AddBackslash(Dir) + FileName) then
    begin
      Result := AddBackslash(Dir) + FileName;
      Exit;
    end;
  end;
end;

function VSCodeFound: Boolean;
begin
  if VSCodePath = '' then
  begin
    VSCodePath := FindOnPath('code.cmd');
    if (VSCodePath = '') and FileExists(ExpandConstant('{localappdata}\Programs\Microsoft VS Code\bin\code.cmd')) then
      VSCodePath := ExpandConstant('{localappdata}\Programs\Microsoft VS Code\bin\code.cmd');
    if (VSCodePath = '') and FileExists(ExpandConstant('{commonpf64}\Microsoft VS Code\bin\code.cmd')) then
      VSCodePath := ExpandConstant('{commonpf64}\Microsoft VS Code\bin\code.cmd');
  end;
  Result := VSCodePath <> '';
end;

function VSCodeCmd(Param: string): string;
begin
  VSCodeFound;
  Result := VSCodePath;
end;

function PythonFound: Boolean;
begin
  if PythonPath = '' then
  begin
    // The Python launcher (py -3) is the most reliable; fall back to python.exe on PATH.
    if FileExists(ExpandConstant('{win}\py.exe')) then begin PythonPath := ExpandConstant('{win}\py.exe'); PythonExtraArgs := '-3'; end
    else if FileExists(ExpandConstant('{localappdata}\Programs\Python\Launcher\py.exe')) then begin PythonPath := ExpandConstant('{localappdata}\Programs\Python\Launcher\py.exe'); PythonExtraArgs := '-3'; end
    else
    begin
      PythonPath := FindOnPath('python.exe');
      // Ignore the Microsoft Store stub, which only opens the Store.
      if Pos('WindowsApps', PythonPath) > 0 then PythonPath := '';
      PythonExtraArgs := '';
    end;
  end;
  Result := PythonPath <> '';
end;

function PythonExe(Param: string): string;
begin
  PythonFound;
  Result := PythonPath;
end;

function PythonArgs(Param: string): string;
begin
  PythonFound;
  Result := PythonExtraArgs;
end;

procedure AddToPath(const Dir: string);
var
  Current: string;
begin
  if not RegQueryStringValue(EnvironmentKeyRoot, EnvironmentKey, 'Path', Current) then Current := '';
  if Pos(';' + Uppercase(Dir) + ';', ';' + Uppercase(Current) + ';') > 0 then Exit;
  if (Current <> '') and (Copy(Current, Length(Current), 1) <> ';') then Current := Current + ';';
  RegWriteExpandStringValue(EnvironmentKeyRoot, EnvironmentKey, 'Path', Current + Dir);
end;

procedure RemoveFromPath(const Dir: string);
var
  Current, Upper, Target: string;
  P: Integer;
begin
  if not RegQueryStringValue(EnvironmentKeyRoot, EnvironmentKey, 'Path', Current) then Exit;
  Current := ';' + Current + ';';
  Upper := Uppercase(Current);
  Target := ';' + Uppercase(Dir) + ';';
  P := Pos(Target, Upper);
  if P = 0 then Exit;
  Delete(Current, P, Length(Target) - 1);
  // Trim the separators added above.
  if Copy(Current, 1, 1) = ';' then Delete(Current, 1, 1);
  if Copy(Current, Length(Current), 1) = ';' then Delete(Current, Length(Current), 1);
  RegWriteExpandStringValue(EnvironmentKeyRoot, EnvironmentKey, 'Path', Current);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('addtopath') then
    AddToPath(ExpandConstant('{app}\bin'));
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
    RemoveFromPath(ExpandConstant('{app}\bin'));
end;
