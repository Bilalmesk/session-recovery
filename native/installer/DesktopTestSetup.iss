#preproc ispp
; Session Recovery Studio x64. Compile the staged inventory.
#define DesktopTestName "Session Recovery Studio"
#define DesktopTestExe "SessionRecovery.DesktopTest.exe"
#define DesktopTestInstallId "91B04669-8D8C-4436-BCDE-A5E12F192866"
#define DesktopTestAppId "{{" + DesktopTestInstallId + "}"
#define DesktopTestRoot "{localappdata}\Bilalmesk\Session Recovery Studio 5.3"
#define DesktopTestVersion "5.3.0"

[Setup]
AppId={#DesktopTestAppId}
AppName={#DesktopTestName}
AppVersion={#DesktopTestVersion}
AppPublisher=Bilal Meskine
VersionInfoVersion={#DesktopTestVersion}
DefaultDirName={#DesktopTestRoot}
UsePreviousAppDir=no
UsePreviousPrivileges=no
DisableDirPage=no
DisableWelcomePage=no
DisableReadyPage=no
DisableProgramGroupPage=yes
DirExistsWarning=no
AppendDefaultDirName=no
Uninstallable=yes
UninstallFilesDir={app}
UninstallLogMode=new
UninstallDisplayIcon={app}\{#DesktopTestExe}
UninstallDisplayName=Session Recovery Studio 5.3 (C#)
PrivilegesRequired=lowest
SetupIconFile=payload\SessionRecovery.ico
SetupArchitecture=x64
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.17763
AllowUNCPath=no
WizardStyle=modern dynamic
SetupMutex=SessionRecovery.DesktopTest.Setup
CloseApplications=no
RestartApplications=no
AlwaysRestart=no
UninstallRestartComputer=no
Compression=lzma2
SolidCompression=yes
OutputDir=artifact
OutputBaseFilename=SessionRecovery-DesktopTest-Setup

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "ar"; MessagesFile: "compiler:Languages\Arabic.isl"

[Messages]
en.WelcomeLabel2=Install Session Recovery Studio for this Windows account. It starts fresh and leaves your current Session Recovery and saved files in place.%n%nIt does not create a background task or open automatically.
en.FinishedLabel=Session Recovery Studio is installed. Choose Launch to open it now, or open Session Recovery Studio 5.3 from Start.
en.ConfirmUninstall=Remove %1? Saved captures and any older installations and data will be kept. Close the Studio before continuing.
en.UninstalledAll=%1 was removed. Saved captures and older installations were kept.
ar.WelcomeLabel2=ثبّت استوديو استعادة الجلسة لحساب Windows الحالي. تبدأ هذه النسخة ببيانات منفصلة ولا تغيّر تطبيق استعادة الجلسة الحالي أو ملفاتك المحفوظة.%n%nلا تُنشئ مهمة في الخلفية ولا تفتح تلقائيًا.
ar.FinishedLabel=تم تثبيت استوديو استعادة الجلسة. يمكنك تشغيله الآن أو من قائمة ابدأ.
ar.ConfirmUninstall=هل تريد إزالة %1؟ ستبقى اللقطات المحفوظة والإصدارات السابقة وبياناتها. أغلق استوديو استعادة الجلسة قبل المتابعة.
ar.UninstalledAll=تمت إزالة %1. تم الاحتفاظ باللقطات المحفوظة والإصدارات السابقة.

[CustomMessages]
en.LaunchDesktopTest=Launch Session Recovery Studio
en.RequireStandardUser=Open Setup from a standard Windows account. Do not run it as administrator.
en.DesktopTestLaunchRefused=The Studio did not open because Setup could not verify the installed files. Keep the app closed until the installation has been checked.
en.DesktopTestVerificationFailed=Studio installation could not be verified
en.DesktopTestVerificationDetail=Some expected files were skipped, missing, or could not be verified. Do not open this installation. This check does not remove files. Your saved data is separate from this installation.
en.UnsafeDesktopTestPath=Setup or removal cannot continue. The Studio location is not the expected local folder or contains a link, a modified package file, or an inaccessible file.
en.DesktopTestAlreadyPresent=The Studio location or app registration already exists. Uninstall the existing Studio in Windows Settings first. If any files remain, move them yourself before trying again.
ar.LaunchDesktopTest=تشغيل استوديو استعادة الجلسة
ar.RequireStandardUser=افتح برنامج التثبيت من حساب مستخدم عادي في Windows. لا تشغّله كمسؤول.
ar.DesktopTestLaunchRefused=لم تُفتح استوديو استعادة الجلسة لأن برنامج التثبيت لم يتمكن من التحقق من الملفات المثبتة. لا تشغّل التطبيق قبل فحص التثبيت.
ar.DesktopTestVerificationFailed=تعذّر التحقق من تثبيت استوديو استعادة الجلسة
ar.DesktopTestVerificationDetail=تم تجاوز بعض الملفات المتوقعة أو كانت مفقودة أو تعذّر التحقق منها. لا تفتح هذا التثبيت. لا يحذف هذا الفحص أي ملفات. بياناتك المحفوظة منفصلة عن هذا التثبيت.
ar.UnsafeDesktopTestPath=يتعذر متابعة التثبيت أو الإزالة. موقع استوديو استعادة الجلسة ليس المجلد المحلي المتوقع أو يحتوي على رابط أو ملف تثبيت معدّل أو ملف يتعذر الوصول إليه.
ar.DesktopTestAlreadyPresent=مجلد الاختبار أو تسجيل التطبيق موجود بالفعل. أزل استوديو استعادة الجلسة الموجودة أولاً من إعدادات Windows. إذا بقيت ملفات، انقلها بنفسك قبل المحاولة مرة أخرى.

#include ".\DesktopTestCompilerChecks.iss"

[Files]
#include ".\DesktopTestPayloadFiles.iss"

[Icons]
Name: "{userprograms}\Session Recovery Studio 5.3"; Filename: "{app}\{#DesktopTestExe}"; WorkingDir: "{app}"; Check: CanCreateStudioShortcut

[Run]
Filename: "{code:ResolveDesktopTestLaunch}"; Description: "{cm:LaunchDesktopTest}"; WorkingDir: "{app}"; Flags: postinstall unchecked skipifsilent nowait runascurrentuser skipifdoesntexist; Check: DesktopTestMayOfferLaunch

[Code]
const
  InvalidAttributes = $FFFFFFFF;
  ReparseAttribute = $400;
  DirectoryAttribute = $10;
  DeviceAttribute = $40;
  FileNotFound = 2;
  PathNotFound = 3;
  FixedDrive = 3;
  TokenQueryAccess = $0008;
  TokenElevationClass = 20;
  PayloadVerificationExitCode = 90;

var
  CopyingPayload, PayloadCopyRefused, PayloadVerified: Boolean;

function CurrentProcessHandle: THandle;
  external 'GetCurrentProcess@kernel32.dll stdcall';
function QueryCurrentProcessToken(Process: THandle; Desired: LongWord; var Token: THandle): BOOL;
  external 'OpenProcessToken@advapi32.dll stdcall';
function QueryTokenElevation(Token: THandle; InfoClass: LongWord;
  var Elevated: LongWord; Capacity: LongWord; var Returned: LongWord): BOOL;
  external 'GetTokenInformation@advapi32.dll stdcall';
function ReleaseTokenHandle(Token: THandle): BOOL;
  external 'CloseHandle@kernel32.dll stdcall';

function SetupTokenIsUnelevated: Boolean;
var
  Token: THandle;
  Elevated, Returned: LongWord;
begin
  Result := False;
  if IsAdmin or IsAdminInstallMode then Exit;
  if not QueryCurrentProcessToken(CurrentProcessHandle, TokenQueryAccess, Token) then Exit;
  try
    Elevated := 1;
    Returned := 0;
    if not QueryTokenElevation(Token, TokenElevationClass, Elevated, 4, Returned) then Exit;
    Result := (Returned = 4) and (Elevated = 0);
  finally
    ReleaseTokenHandle(Token);
  end;
end;

function InitializeSetup: Boolean;
begin
  Result := SetupTokenIsUnelevated;
  if not Result then
  begin
    Log('Studio refused an elevated or unverifiable Setup token.');
    if not WizardSilent then
      MsgBox(CustomMessage('RequireStandardUser'), mbError, MB_OK);
  end;
end;

function FileAttributes(const Path: String): LongWord;
  external 'GetFileAttributesW@kernel32.dll stdcall';
function DriveType(const RootPath: String): LongWord;
  external 'GetDriveTypeW@kernel32.dll stdcall';

function FailureMeansAbsent: Boolean;
var
  LastCallError: LongWord;
begin
  LastCallError := DLLGetLastError;
  Result := (LastCallError = FileNotFound) or (LastCallError = PathNotFound);
end;

function FileIsAbsent(const Path: String): Boolean;
begin
  Result := False;
  if FileAttributes(Path) <> InvalidAttributes then Exit;
  Result := FailureMeansAbsent;
end;

function DirectEntryMatches(const Path: String; ExpectDirectory, AllowMissing: Boolean): Boolean;
var
  Attributes: LongWord;
begin
  Attributes := FileAttributes(Path);
  if Attributes = InvalidAttributes then
  begin
    Result := False;
    if AllowMissing then Result := FailureMeansAbsent;
  end
  else
    Result := ((Attributes and (ReparseAttribute or DeviceAttribute)) = 0) and
      (((Attributes and DirectoryAttribute) <> 0) = ExpectDirectory);
end;

function DirectoryIsDirectOrMissing(const Path: String): Boolean;
begin
  Result := DirectEntryMatches(Path, True, True);
end;

function FileIsDirectOrMissing(const Path: String): Boolean;
begin
  Result := DirectEntryMatches(Path, False, True);
end;

function DirectDirectoryChain(const Path, Drive: String): Boolean;
var
  Parent: String;
begin
  Result := False;
  if CompareText(Path, Drive) = 0 then
  begin
    Result := DirectoryIsDirectOrMissing(Drive);
    Exit;
  end;
  Parent := ExtractFileDir(Path);
  if (Length(Parent) < Length(Drive)) or (Length(Parent) >= Length(Path)) then Exit;
  if not DirectDirectoryChain(Parent, Drive) then Exit;
  Result := DirectoryIsDirectOrMissing(Path);
end;

function CanCreateStudioShortcut: Boolean;
var
  Folder, Drive: String;
begin
  Result := False;
  Folder := ExpandConstant('{userprograms}');
  if Length(Folder) < 4 then Exit;
  Drive := Copy(Folder, 1, 3);
  if DriveType(Drive) <> FixedDrive then Exit;
  if not DirectDirectoryChain(Folder, Drive) then Exit;
  Result := FileIsAbsent(AddBackslash(Folder) + 'Session Recovery Studio 5.3.lnk');
end;

function OnlyFixedLocalInstallRoot(const Path: String): Boolean;
var
  Drive: String;
begin
  Result := False;
  if Length(Path) < 4 then Exit;
  if (Path[2] <> ':') or (Path[3] <> '\') then Exit;
  if CompareText(Path, ExpandConstant('{#DesktopTestRoot}')) <> 0 then Exit;
  Drive := Copy(Path, 1, 3);
  if DriveType(Drive) <> FixedDrive then Exit;
  { Check ancestors from the drive down. A deeper attribute query must not
    cross a known parent link. This is not an OS directory handle lease. }
  Result := DirectDirectoryChain(Path, Drive);
end;

function ExistingTestRegistration: Boolean;
var
  Key: String;
begin
  Key := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\' +
    '{' + '{#DesktopTestInstallId}' + '}_is1';
  Result := RegKeyExists(HKCU64, Key) or RegKeyExists(HKCU32, Key);
end;

procedure InitializeWizard;
begin
  WizardForm.DirEdit.ReadOnly := True;
  WizardForm.DirBrowseButton.Enabled := False;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Path: String;
begin
  Path := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  if not OnlyFixedLocalInstallRoot(Path) then
    Result := CustomMessage('UnsafeDesktopTestPath')
  else if not FileIsAbsent(Path) then
    Result := CustomMessage('DesktopTestAlreadyPresent')
  else if ExistingTestRegistration then
    Result := CustomMessage('DesktopTestAlreadyPresent')
  else
    Result := '';
end;

function CanInstallOwnedFile(const Expr: String): Boolean;
var
  Path, Root: String;
begin
  Result := False;
  try
    Root := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
    Path := ExpandConstant(Expr);
    if not OnlyFixedLocalInstallRoot(Root) then Exit;
    if not DirectDirectoryChain(ExtractFileDir(Path), Copy(Root, 1, 3)) then Exit;
    Result := FileIsAbsent(Path);
  finally
    { [Files] Check=False only skips the entry. Remember a copy-time veto
      even if some other operation later creates byte-identical content. }
    if CopyingPayload and not Result then PayloadCopyRefused := True;
  end;
end;

function PackageFileMatches(const Path, ExpectedSha256: String; AllowMissing: Boolean): Boolean;
begin
  Result := False;
  if not DirectEntryMatches(Path, False, False) then
  begin
    if AllowMissing then Result := FileIsAbsent(Path);
    Exit;
  end;
  try
    Result := CompareText(GetSHA256OfFile(Path), ExpectedSha256) = 0;
  except
    { A changed or unreadable filename is no longer proved to be ours. }
    Result := False;
  end;
end;

#include ".\DesktopTestPayloadGuards.iss"

function VerifiedInstalledRoot: String;
var
  Root: String;
begin
  Result := '';
  try
    Root := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
    if not OnlyFixedLocalInstallRoot(Root) then Exit;
    if not DirectEntryMatches(Root, True, False) then Exit;
    if not DesktopTestPayloadMatches(False) then Exit;
    Result := Root;
  except
    Result := '';
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then CopyingPayload := True;
  if CurStep = ssPostInstall then
  begin
    CopyingPayload := False;
    if not PayloadCopyRefused then
      PayloadVerified := VerifiedInstalledRoot <> '';
    if not PayloadVerified then Log('Studio post-copy file verification failed.');
  end;
end;

procedure CurPageChanged(PageID: Integer);
begin
  if (PageID = wpFinished) and not PayloadVerified then
  begin
    WizardForm.FinishedHeadingLabel.Caption := CustomMessage('DesktopTestVerificationFailed');
    WizardForm.FinishedLabel.Caption := CustomMessage('DesktopTestVerificationDetail');
  end;
end;

function GetCustomSetupExitCode: Integer;
begin
  Result := 0;
  if not PayloadVerified then Result := PayloadVerificationExitCode;
end;

function DesktopTestMayOfferLaunch: Boolean;
begin
  Result := PayloadVerified and not WizardSilent;
end;

function ResolveDesktopTestLaunch(Param: String): String;
var
  Root: String;
begin
  { Inno 7.1.1 resolves Filename in ProcessRunEntry, not just while drawing
    the Finish list. BeforeInstall exceptions do not veto a Run entry.
    Return no executable on refusal; skipifdoesntexist then skips it. }
  Result := '';
  if WizardSilent then Exit;
  if not PayloadVerified then Exit;
  { Retire the prior result before revalidation. If resolving the path
    raises, Inno will not start a process or report this guard passed. }
  PayloadVerified := False;
  if not SetupTokenIsUnelevated then
  begin
    MsgBox(CustomMessage('RequireStandardUser'), mbError, MB_OK);
    Exit;
  end;
  Root := VerifiedInstalledRoot;
  if Root <> '' then
  begin
    Result := AddBackslash(Root) + '{#DesktopTestExe}';
    PayloadVerified := True;
    Exit;
  end;
  MsgBox(CustomMessage('DesktopTestLaunchRefused'), mbError, MB_OK);
end;

function InitializeUninstall: Boolean;
begin
  Result := OnlyFixedLocalInstallRoot(RemoveBackslashUnlessRoot(ExpandConstant('{app}')));
  if Result then Result := DirExists(ExpandConstant('{app}'));
  if Result then Result := FileIsDirectOrMissing(ExpandConstant('{app}\unins000.dat'));
  if Result then Result := FileIsDirectOrMissing(ExpandConstant('{app}\unins000.exe'));
  if Result then Result := DesktopTestPayloadMatches(True);
  if not Result then
    SuppressibleMsgBox(CustomMessage('UnsafeDesktopTestPath'), mbError, MB_OK, IDOK);
end;


procedure RemoveStudioPairing(Vendor: String);
var
  Key, Expected, Actual: String;
begin
  Key := 'Software\' + Vendor + '\NativeMessagingHosts\com.bilalmesk.session_recovery_studio';
  Expected := ExpandConstant('{localappdata}\Bilalmesk\Session Recovery Studio 5.3 Connector\studio53.json');
  if RegQueryStringValue(HKCU, Key, '', Actual) then
    if CompareText(Actual, Expected) = 0 then
      RegDeleteValue(HKCU, Key, '');
end;

// Only the account's explicit opt-in for this exact installation is ours.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  RunKey, ValueName, Expected, Actual: String;
begin
  if CurUninstallStep <> usUninstall then Exit;
  RemoveStudioPairing('Google\Chrome');
  RemoveStudioPairing('BraveSoftware\Brave-Browser');
  RemoveStudioPairing('Microsoft\Edge');
  RemoveStudioPairing('Chromium');
  RunKey := 'Software\Microsoft\Windows\CurrentVersion\Run';
  ValueName := 'Bilalmesk.SessionRecovery.Studio53';
  Expected := '"' + ExpandConstant('{app}\{#DesktopTestExe}') + '" --sign-in';
  if RegQueryStringValue(HKCU, RunKey, ValueName, Actual) then
    if CompareText(Actual, Expected) = 0 then
      RegDeleteValue(HKCU, RunKey, ValueName);
end;
