; Gropik CafeOS installer (Inno Setup 6). Build: first tools\build.ps1 (creates dist\), then:  iscc installer\Gropik.iss
; Result: installer-out\GropikCafeOS-Setup.exe, one file for every PC. The wizard asks "Server or Client?" and for a client the pairing details.
; It copies the program files, then runs the same setup.ps1 that does the real work (services, certificate, firewall, pairing).

[Setup]
AppName=Gropik CafeOS
AppVersion=1.0.0
AppPublisher=Gropik
DefaultDirName={commonpf}\Gropik\Setup
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\installer-out
OutputBaseFilename=GropikCafeOS-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayName=Gropik CafeOS

[Files]
Source: "..\dist\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[UninstallRun]
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\setup.ps1"" -Uninstall"; RunOnceId: "GropikUninstall"; Flags: waituntilterminated

[Code]
var
  RolePage: TInputOptionWizardPage;
  ClientPage: TInputQueryWizardPage;

procedure InitializeWizard;
begin
  RolePage := CreateInputOptionPage(wpWelcome, 'What is this PC?', 'Choose the role of this computer.',
    'A PC is either the server or a client, never both. To try both on one machine, use a virtual machine.', True, False);
  RolePage.Add('Server: the admin PC (dashboard, timers, database)');
  RolePage.Add('Client: a customer PC (lock screen, timer, remote control by the server)');
  RolePage.SelectedValueIndex := 0;

  ClientPage := CreateInputQueryPage(RolePage.ID, 'Connect this PC to the server',
    'In the dashboard open Settings and click "Generate pairing code" (valid 10 minutes).', '');
  ClientPage.Add('Pairing code (for example 4821-7730):', False);
  ClientPage.Add('Name for this PC (for example PC-01):', False);
  ClientPage.Add('Server address (leave empty to find the server automatically):', False);
  ClientPage.Add('Server fingerprint from the dashboard Settings (optional):', False);
end;

function IsClient: Boolean;
begin
  Result := RolePage.SelectedValueIndex = 1;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (PageID = ClientPage.ID) and (not IsClient);
end;

function OnlyChars(const S, Allowed: String): Boolean;
var
  I: Integer;
begin
  Result := True;
  for I := 1 to Length(S) do
    if Pos(Copy(S, I, 1), Allowed) = 0 then begin Result := False; Exit; end;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Code, PcName, Addr, Fp: String;
begin
  Result := True;
  if CurPageID <> ClientPage.ID then Exit;
  Code := Trim(ClientPage.Values[0]); PcName := Trim(ClientPage.Values[1]);
  Addr := Trim(ClientPage.Values[2]); Fp := Trim(ClientPage.Values[3]);
  { Only plain characters are allowed: these values are passed on to PowerShell. }
  if (Length(Code) <> 9) or (not OnlyChars(Code, '0123456789-')) then
  begin MsgBox('The pairing code looks like 4821-7730.', mbError, MB_OK); Result := False; Exit; end;
  if (Length(PcName) < 1) or (Length(PcName) > 40) or (not OnlyChars(PcName, 'abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789 _-')) then
  begin MsgBox('The PC name may use letters, numbers, spaces, dash and underscore (up to 40 characters).', mbError, MB_OK); Result := False; Exit; end;
  if (Addr <> '') and ((Pos('https://', Addr) <> 1) or (not OnlyChars(Addr, 'abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789:/.-_'))) then
  begin MsgBox('The server address must start with https:// (for example https://192.168.1.10:5443), or be left empty.', mbError, MB_OK); Result := False; Exit; end;
  if (Fp <> '') and (not OnlyChars(Fp, '0123456789abcdefABCDEF: ')) then
  begin MsgBox('The fingerprint may only contain 0-9, A-F and colons.', mbError, MB_OK); Result := False; Exit; end;
end;

function SetupArgs: String;
begin
  if not IsClient then
    Result := '-Role Server -Pause'
  else
  begin
    Result := '-Role Client -Pause -Code "' + Trim(ClientPage.Values[0]) + '" -Name "' + Trim(ClientPage.Values[1]) + '"';
    if Trim(ClientPage.Values[2]) <> '' then Result := Result + ' -Server "' + Trim(ClientPage.Values[2]) + '"';
    if Trim(ClientPage.Values[3]) <> '' then Result := Result + ' -Fingerprint "' + Trim(ClientPage.Values[3]) + '"';
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
begin
  if CurStep = ssPostInstall then
  begin
    { A console window opens on purpose: a client shows the server fingerprint there and asks you to confirm it. }
    if (not Exec('powershell.exe', '-NoProfile -ExecutionPolicy Bypass -File "' + ExpandConstant('{app}\setup.ps1') + '" ' + SetupArgs,
                 ExpandConstant('{app}'), SW_SHOW, ewWaitUntilTerminated, ResultCode)) or (ResultCode <> 0) then
      MsgBox('Setup could not finish (code ' + IntToStr(ResultCode) + '). The window that opened shows the reason. Nothing was started.', mbError, MB_OK);
  end;
end;
