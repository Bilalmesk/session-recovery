; Standalone synthetic preview only. This is not an upgrade for Session Recovery.
#include "BuildConfig.iss"

#define PreviewName "Session Recovery Preview"
#define PreviewExe "SessionRecovery.Preview.exe"
#define PreviewRoot "{localappdata}\Bilalmesk\Session Recovery Preview"
#define PreviewVersion "0.1.0"

[Setup]
AppId={{4B746EB3-A4AE-4A38-8B33-EB20C67C9543}
AppName={#PreviewName}
AppVersion={#PreviewVersion}
AppPublisher=Bilal Meskine
VersionInfoVersion={#PreviewVersion}
DefaultDirName={#PreviewRoot}
UsePreviousAppDir=no
DisableDirPage=no
DisableWelcomePage=no
DisableReadyPage=no
DisableProgramGroupPage=yes
DirExistsWarning=no
AppendDefaultDirName=no
Uninstallable=yes
UninstallFilesDir={app}
UninstallDisplayIcon={app}\{#PreviewExe}
UninstallDisplayName={#PreviewName}
PrivilegesRequired=lowest
SetupArchitecture=x64
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.17763
WizardStyle=modern dynamic
CloseApplications=no
RestartApplications=no
AlwaysRestart=no
UninstallRestartComputer=no
Compression=lzma2
SolidCompression=yes
OutputDir=artifact
OutputBaseFilename=Setup
#if HavePreviewIcon
SetupIconFile=Preview.ico
#endif

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "ar"; MessagesFile: "compiler:Languages\Arabic.isl"

[Messages]
en.WelcomeLabel2=Install the preview for this Windows account. It works alongside the current Session Recovery and does not read or change your saved sessions.%n%nNo background task is installed, and the preview will not open automatically.
en.FinishedLabel=The preview is installed. Select the launch option below to open it now, or open it later from Start. The current Session Recovery and your saved data were not changed.
en.ConfirmUninstall=Remove %1 and its Start menu shortcut? The current Session Recovery, saved sessions, settings and exported files will be kept.
en.UninstalledAll=%1 was removed. Data and exported files were kept.
ar.WelcomeLabel2=ثبّت المعاينة لحساب Windows الحالي. تعمل بجانب تطبيق استعادة الجلسة الحالي ولا تقرأ جلساتك المحفوظة أو تغيّرها.%n%nلن يتم تثبيت أي مهمة في الخلفية، ولن تُفتح المعاينة تلقائيًا.
ar.FinishedLabel=تم تثبيت المعاينة. حدّد خيار التشغيل أدناه لفتحها الآن، أو افتحها لاحقًا من قائمة ابدأ. لم يتغيّر تطبيق استعادة الجلسة الحالي أو بياناتك المحفوظة.
ar.ConfirmUninstall=هل تريد إزالة %1 واختصارها في قائمة ابدأ؟ سيبقى تطبيق استعادة الجلسة الحالي والجلسات المحفوظة والإعدادات والملفات المصدّرة.
ar.UninstalledAll=تمت إزالة %1. تم الاحتفاظ بالبيانات والملفات المصدّرة.

[CustomMessages]
en.LaunchPreview=Launch Session Recovery Preview
ar.LaunchPreview=تشغيل معاينة استعادة الجلسة
en.UnsafePreviewLocation=Setup or removal cannot continue because the preview folder was changed or includes a link. No preview files were changed.
en.PreviewLocationInUse=The preview folder already contains files. If a preview is installed, remove it in Settings > Apps. Move any remaining files to another folder before installing again.
ar.UnsafePreviewLocation=يتعذر متابعة التثبيت أو الإزالة لأن مجلد المعاينة تغيّر أو يحتوي على رابط. لم تتغيّر ملفات المعاينة.
ar.PreviewLocationInUse=يحتوي مجلد المعاينة على ملفات. إذا كانت المعاينة مثبتة فأزلها من الإعدادات > التطبيقات، وانقل أي ملفات متبقية إلى مجلد آخر قبل إعادة التثبيت.

[Files]
; Generated literal copy rules. No wildcard extraction or cleanup rule.
#include "PayloadFiles.iss"

[Icons]
Name: "{userprograms}\Session Recovery Preview"; Filename: "{app}\{#PreviewExe}"; WorkingDir: "{app}"

[Run]
; Explicit finish-page choice. Silent installs must never start the preview.
Filename: "{app}\{#PreviewExe}"; Description: "{cm:LaunchPreview}"; WorkingDir: "{app}"; Flags: postinstall unchecked skipifsilent nowait runasoriginaluser

[Code]
const
  InvalidFileAttributes = $FFFFFFFF;
  FileAttributeReparsePoint = $400;

function FileAttributes(const FileName: String): LongWord;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function HasReparsePoint(const FileName: String): Boolean;
var
  Attributes: LongWord;
begin
  Attributes := FileAttributes(FileName);
  Result := (Attributes <> InvalidFileAttributes) and
    ((Attributes and FileAttributeReparsePoint) <> 0);
end;

function TreeIsDirect(Path: String): Boolean;
var
  Parent: String;
begin
  Result := False;
  while Length(Path) > 0 do
  begin
    if HasReparsePoint(Path) then
      Exit;
    Parent := ExtractFileDir(Path);
    if (Parent = '') or (Parent = Path) then
      Break;
    Path := Parent;
  end;
  Result := True;
end;

function PreviewLocationIsSafe: Boolean;
var
  Path: String;
begin
  Path := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  Result := False;
  if Length(Path) < 4 then Exit;
  if (Path[2] <> ':') or (Path[3] <> '\') then Exit;
  Result := (CompareText(Path, ExpandConstant('{#PreviewRoot}')) = 0) and TreeIsDirect(Path);
end;

function DirectoryIsEmpty(const Path: String): Boolean;
var
  Entry: TFindRec;
begin
  Result := True;
  if not FindFirst(AddBackslash(Path) + '*', Entry) then
    Exit;
  try
    repeat
      if (Entry.Name <> '.') and (Entry.Name <> '..') then
      begin
        Result := False;
        Exit;
      end;
    until not FindNext(Entry);
  finally
    FindClose(Entry);
  end;
end;

procedure InitializeWizard;
begin
  { Allow the user to review the location without routing preview files to
    a legacy or arbitrary directory. PrepareToInstall also rejects /DIR. }
  WizardForm.DirEdit.ReadOnly := True;
  WizardForm.DirBrowseButton.Enabled := False;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Path: String;
begin
  Path := ExpandConstant('{app}');
  if not PreviewLocationIsSafe then
    Result := CustomMessage('UnsafePreviewLocation')
  else if FileExists(Path) or not DirectoryIsEmpty(Path) then
    Result := CustomMessage('PreviewLocationInUse')
  else
    Result := '';
end;

#include "PayloadGuards.iss"

function InitializeUninstall: Boolean;
begin
  { Default removal uses Inno's exact file log only; also refuse reparse
    points planted among those paths before invoking the log at all. }
  Result := PreviewLocationIsSafe;
  if Result then Result := PayloadIsDirect;
  if not Result then
    SuppressibleMsgBox(CustomMessage('UnsafePreviewLocation'), mbError, MB_OK, IDOK);
end;
