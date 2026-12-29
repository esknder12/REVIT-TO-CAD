; SheetMerge installer (Inno Setup 6)
; Build the payloads first with tools\build.ps1 (dist\Revit<Year>\...),
; then open this script in Inno Setup Compiler and compile.
; The installer only installs editions for Revit versions detected on the PC.

#define MyAppName "SheetMerge"
#define MyAppVersion "1.0.13"
#define MyAppPublisher "SheetMerge"

[Setup]
AppId={{52A5412E-8BE3-4691-8FDE-9BBDE39730BF}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL=https://github.com/esknder12/REVIT-TO-CAD
DefaultDirName={userappdata}\SheetMerge
DisableDirPage=yes
DefaultGroupName=SheetMerge
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\dist\installer
OutputBaseFilename=SheetMerge-Setup-{#MyAppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Code]
var AnyEditionInstalled: Boolean;

function RevitExeFound(Root: string; Year: string): Boolean;
begin
  Result := FileExists(Root + '\Autodesk\Revit ' + Year + '\Revit.exe') or
            DirExists(Root + '\Autodesk\Revit ' + Year);
end;

function RevitInstalled(Year: string): Boolean;
begin
  Result := RevitExeFound(ExpandConstant('{commonpf}'), Year) or
            RevitExeFound(ExpandConstant('{commonpf32}'), Year) or
            RevitExeFound('D:\Program Files', Year);
end;

function WriteAddin(Year: string; AssemblyPath: string): Boolean;
var
  Path, Content: string;
begin
  Path := ExpandConstant('{userappdata}') + '\Autodesk\Revit\Addins\' + Year + '\SheetMerge.addin';
  ForceDirectories(ExtractFileDir(Path));
  Content :=
    '<?xml version="1.0" encoding="utf-8"?>' + #13#10 +
    '<RevitAddIns>' + #13#10 +
    '  <AddIn Type="Application">' + #13#10 +
    '    <Name>SheetMerge</Name>' + #13#10 +
    '    <Assembly>' + AssemblyPath + '</Assembly>' + #13#10 +
    '    <AddInId>c24f0472-03f7-4f11-ac8b-da068aed85d9</AddInId>' + #13#10 +
    '    <FullClassName>SheetMerge.Revit.Shared.SheetMergeApp</FullClassName>' + #13#10 +
    '    <VendorId>SMRG</VendorId>' + #13#10 +
    '    <VendorDescription>SheetMerge - Revit sheets to one merged DWG</VendorDescription>' + #13#10 +
    '  </AddIn>' + #13#10 +
    '</RevitAddIns>';
  Result := SaveStringToFile(Path, Content, False);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var Root: string;
begin
  if CurStep = ssPostInstall then
  begin
    Root := ExpandConstant('{userappdata}') + '\SheetMerge';
    if RevitInstalled('2023') and FileExists(Root + '\Revit2023\SheetMerge.Revit2023.dll') then begin WriteAddin('2023', Root + '\Revit2023\SheetMerge.Revit2023.dll'); AnyEditionInstalled := True; end;
    if RevitInstalled('2024') and FileExists(Root + '\Revit2024\SheetMerge.Revit2024.dll') then begin WriteAddin('2024', Root + '\Revit2024\SheetMerge.Revit2024.dll'); AnyEditionInstalled := True; end;
    if RevitInstalled('2025') and FileExists(Root + '\Revit2025\SheetMerge.Revit2025.dll') then begin WriteAddin('2025', Root + '\Revit2025\SheetMerge.Revit2025.dll'); AnyEditionInstalled := True; end;
    if RevitInstalled('2026') and FileExists(Root + '\Revit2026\SheetMerge.Revit2026.dll') then begin WriteAddin('2026', Root + '\Revit2026\SheetMerge.Revit2026.dll'); AnyEditionInstalled := True; end;
    if RevitInstalled('2027') and FileExists(Root + '\Revit2027\SheetMerge.Revit2027.dll') then begin WriteAddin('2027', Root + '\Revit2027\SheetMerge.Revit2027.dll'); AnyEditionInstalled := True; end;
    if AnyEditionInstalled then
    begin
      MsgBox('SheetMerge was installed successfully.' + #13#10 + #13#10 +
        'Please close and reopen Revit - the SheetMerge ribbon tab appears after a restart.', mbInformation, MB_OK);
    end
    else
    begin
      MsgBox('SheetMerge did NOT find a compatible Revit installation (2023-2027), so nothing was registered.' + #13#10 + #13#10 +
        'Please screenshot this message and send it to the developer.', mbError, MB_OK);
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var Year: string;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    Year := '2023'; DelTree(ExpandConstant('{userappdata}') + '\Autodesk\Revit\Addins\' + Year + '\SheetMerge.addin', False, True, False);
    Year := '2024'; DelTree(ExpandConstant('{userappdata}') + '\Autodesk\Revit\Addins\' + Year + '\SheetMerge.addin', False, True, False);
    Year := '2025'; DelTree(ExpandConstant('{userappdata}') + '\Autodesk\Revit\Addins\' + Year + '\SheetMerge.addin', False, True, False);
    Year := '2026'; DelTree(ExpandConstant('{userappdata}') + '\Autodesk\Revit\Addins\' + Year + '\SheetMerge.addin', False, True, False);
    Year := '2027'; DelTree(ExpandConstant('{userappdata}') + '\Autodesk\Revit\Addins\' + Year + '\SheetMerge.addin', False, True, False);
  end;
end;

function RevitInstalled_2023: Boolean;
begin
  Result := RevitInstalled('2023');
end;

function RevitInstalled_2024: Boolean;
begin
  Result := RevitInstalled('2024');
end;

function RevitInstalled_2025: Boolean;
begin
  Result := RevitInstalled('2025');
end;

function RevitInstalled_2026: Boolean;
begin
  Result := RevitInstalled('2026');
end;

function RevitInstalled_2027: Boolean;
begin
  Result := RevitInstalled('2027');
end;

[Files]
Source: "..\dist\Revit2023\SheetMerge\*"; DestDir: "{userappdata}\SheetMerge\Revit2023"; Flags: ignoreversion recursesubdirs createallsubdirs; Check: RevitInstalled_2023
Source: "..\dist\Revit2024\SheetMerge\*"; DestDir: "{userappdata}\SheetMerge\Revit2024"; Flags: ignoreversion recursesubdirs createallsubdirs; Check: RevitInstalled_2024
Source: "..\dist\Revit2025\SheetMerge\*"; DestDir: "{userappdata}\SheetMerge\Revit2025"; Flags: ignoreversion recursesubdirs createallsubdirs; Check: RevitInstalled_2025
Source: "..\dist\Revit2026\SheetMerge\*"; DestDir: "{userappdata}\SheetMerge\Revit2026"; Flags: ignoreversion recursesubdirs createallsubdirs; Check: RevitInstalled_2026
Source: "..\dist\Revit2027\SheetMerge\*"; DestDir: "{userappdata}\SheetMerge\Revit2027"; Flags: ignoreversion recursesubdirs createallsubdirs; Check: RevitInstalled_2027


[Icons]
Name: "{group}\SheetMerge (user folder)"; Filename: "{userappdata}\SheetMerge"

[UninstallDelete]
; Payload folders are removed with the app dir; settings/presets/logs in
; %APPDATA%\SheetMerge root files are intentionally kept by default is NOT
; guaranteed - uninstall removes installed files only.
