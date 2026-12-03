; VideoJaNai setup installer (Inno Setup 6).
;
; Wraps the slim core tree the package builder (BuildVideoJaNai) produces into a per-user
; Windows installer. Built in CI by deploy.yml:
;   ISCC.exe installer\videojanai.iss /DAppVersion=<ver> /DSourceDir=<tree>
;
; PER-USER, NO ADMIN, by necessity: the app writes into its own folder at runtime (TensorRT
; engines build into animejanai\onnx, the updater + in-app component manager extract component
; packs and self-update in place). A Program Files install would break those writes for a
; standard user, so the default location is %LOCALAPPDATA%\Programs.
;
; The GPU-specific components (TensorRT runtime + the GPU's builder kernels, RIFE models) are NOT
; bundled - they download post-install via VideoJaNaiUpdater.exe, GPU-matched, keeping the
; installer small. A failed download is non-fatal: open VideoJaNai's App Settings later to finish.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #error Define SourceDir (the built slim tree) with /DSourceDir=...
#endif

#define AppName "VideoJaNai"
#define Publisher "the-database"
#define AppExe "VideoJaNai.exe"
#define UpdaterExe "VideoJaNaiUpdater.exe"

[Setup]
; VideoJaNaiUpdater (StoreCopy.SetupInstallLocations in VideoJaNai.Core) reads this AppId's uninstall
; entry (HKCU ...\Uninstall\<AppId>_is1) to tell this install from a copy of its folder; keep them in
; sync (VideoJaNai.Core.Tests checks it).
AppId={{B7E4D2A1-3C56-4F89-9A2B-1D3E5F7A9C04}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#Publisher}
AppPublisherURL=https://github.com/the-database/VideoJaNai
WizardStyle=modern
; Per-user install: no elevation, lands in %LOCALAPPDATA%\Programs\VideoJaNai,
; directory still changeable on the standard page.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName} {#AppVersion}
OutputBaseFilename=VideoJaNai-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
; Compress up to 4 LZMA2 blocks at once (the CI runner has 4 vCPUs): about 40% less build time
; for about 0.4% more setup size. Decompressing in Setup is unchanged.
LZMANumBlockThreads=4
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; Flags: unchecked

[Files]
; The updater needs its own entry (not just the wildcard) so ExtractTemporaryFile can run it for
; GPU detection during the wizard; exclude it from the wildcard to avoid listing it twice.
Source: "{#SourceDir}\{#UpdaterExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "{#UpdaterExe}"; Flags: recursesubdirs createallsubdirs ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{group}\Uninstall {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

; First drop this install's ref in its pack store: the per-user one (%LOCALAPPDATA%\the-database\aji,
; shared with other apps), or the folder aji-runtime.conf beside aji-runtime.exe names (inside this
; install or one the user chose in App Settings > Storage; aji-runtime reads it). The TensorRT runtime
; no other installed app uses is removed with it. An install from before the store has no
; aji-runtime.exe; without it, or with the store's drive unplugged, the folder's deletion below leaves
; a dead ref that the store frees later anyway. A store inside the install goes with the folder.
; --app-path: the plain ref is dropped only while it names this install's VideoJaNai.exe (the path the
; updater writes it with); a ref another copy wrote is left alone (aji-runtime 0.3.0+, which this
; package ships).
[UninstallRun]
Filename: "{app}\aji-runtime.exe"; Parameters: "unref --app-id videojanai --app-path ""{app}\{#AppExe}"""; Flags: runhidden skipifdoesntexist waituntilterminated; RunOnceId: "videojanai-unref"

; Remove the whole per-user app folder on uninstall, including files created at runtime that the
; installer never tracked (built engines + timing caches in animejanai\onnx, downloaded component
; packs, components.json, logs, app state).
[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Code]
var
  CompPage: TInputOptionWizardPage;
  GpuName: String;
  HasNvidia: Boolean;  // an NVIDIA GPU TensorRT runs on (RTX 20 / GTX 16-series or newer)
  TooOldGpu: String;  // the NVIDIA GPUs too old for TensorRT (GTX 10-series and older), if any
  TrtPacks: String;   // comma-separated, detected at wizard start (best-effort); includes trt-rtx
                      // (TensorRT-RTX, installed next to TensorRT) on RTX 20 / GTX 16-series and newer
  TrtSize: String;    // TrtPacks' download size ("2.3 GB"), when known
  NativeGpu: Boolean; // an NVIDIA GPU that runs CUDA without TensorRT (RTX 30 and newer), where
                      // TensorRT is optional and off by default; otherwise CUDA needs it (RTX 20 /
                      // GTX 16 series)
  RifePack: String;
  DeclineReadFor: String; // the {app} whose TensorRT decline the Components page last applied

// Whether the install in Dir turned TensorRT down and doesn't have it: components.json's "declined"
// array holds "tensorrt" and its "installed" has no trt-runtime (TensorRtChoice.Declined in
// VideoJaNai.Core). The file is the updater's (ComponentsFile.Write); with whitespace dropped this is
// the same match as AppRun's: "declined":[ ... "tensorrt" ... ].
function TensorRtDeclinedIn(Dir: String): Boolean;
var
  Raw: AnsiString;
  S, Declined: String;
  p, q: Integer;
begin
  Result := False;
  if not LoadStringFromFile(AddBackslash(Dir) + 'components.json', Raw) then
    Exit;
  S := String(Raw);
  StringChangeEx(S, ' ', '', True);
  StringChangeEx(S, #9, '', True);
  StringChangeEx(S, #13, '', True);
  StringChangeEx(S, #10, '', True);
  p := Pos('"declined":[', S);
  if p = 0 then
    Exit;
  Declined := Copy(S, p + 12, Length(S));
  q := Pos(']', Declined);
  if q = 0 then
    Exit;
  Result := (Pos('"tensorrt"', Copy(Declined, 1, q - 1)) > 0) and (Pos('"trt-runtime":', S) = 0);
end;

// Whether the install in Dir has TensorRT: components.json records trt-runtime, or the inference
// folder has trtexec, or its aji-runtime.json names the store's TensorRT pack ("trt").
function TensorRtInstalledIn(Dir: String): Boolean;
var
  Raw: AnsiString;
  S: String;
begin
  Result := FileExists(AddBackslash(Dir) + 'animejanai\inference\trtexec.exe');
  if (not Result) and LoadStringFromFile(AddBackslash(Dir) + 'components.json', Raw) then
  begin
    S := String(Raw);
    StringChangeEx(S, ' ', '', True);
    Result := Pos('"trt-runtime":', S) > 0;
  end;
  if (not Result) and LoadStringFromFile(AddBackslash(Dir) + 'animejanai\inference\aji-runtime.json', Raw) then
  begin
    S := String(Raw);
    StringChangeEx(S, ' ', '', True);
    Result := Pos('"trt":"', S) > 0;
  end;
end;

// The TensorRT box's default for the install in Dir: on with an NVIDIA GPU that needs it (RTX 20 /
// GTX 16 series alone), off on RTX 30 and newer (the built-in CUDA kernels run every default model)
// unless that install already has TensorRT, and off where it was turned down.
function TensorRtDefault(Dir: String): Boolean;
begin
  Result := HasNvidia and not TensorRtDeclinedIn(Dir) and ((not NativeGpu) or TensorRtInstalledIn(Dir));
end;

// Run VideoJaNaiUpdater.exe --recommend (from the given exe path), capturing its KEY=value lines
// into the globals. Returns False if it could not be run.
function RunRecommend(ExePath: String): Boolean;
var
  TmpFile, Cmd: String;
  Lines: TArrayOfString;
  i, eq: Integer;
  key, val: String;
  rc: Integer;
begin
  Result := False;
  TmpFile := ExpandConstant('{tmp}\vjn-recommend.txt');
  Cmd := '/C ""' + ExePath + '" --recommend > "' + TmpFile + '" 2>&1"';
  if not Exec(ExpandConstant('{cmd}'), Cmd, '', SW_HIDE, ewWaitUntilTerminated, rc) then
    Exit;
  if not LoadStringsFromFile(TmpFile, Lines) then
    Exit;
  for i := 0 to GetArrayLength(Lines) - 1 do
  begin
    eq := Pos('=', Lines[i]);
    if eq > 0 then
    begin
      key := Copy(Lines[i], 1, eq - 1);
      val := Copy(Lines[i], eq + 1, Length(Lines[i]) - eq);
      if key = 'NVIDIA' then HasNvidia := (val = '1')
      else if key = 'GPU' then GpuName := val
      else if key = 'NVIDIA_TOO_OLD' then TooOldGpu := val
      else if key = 'TRT_PACKS' then TrtPacks := val
      else if key = 'TRT_SIZE' then TrtSize := val
      else if key = 'NVIDIA_NATIVE' then NativeGpu := (val = '1')
      else if key = 'RIFE' then RifePack := val;
    end;
  end;
  Result := True;
end;

procedure InitializeWizard;
var
  ExePath, trtLabel: String;
begin
  GpuName := '';
  HasNvidia := False;
  TooOldGpu := '';
  TrtPacks := '';
  TrtSize := '';
  NativeGpu := False;
  RifePack := 'rife';
  DeclineReadFor := '';

  ExtractTemporaryFile('{#UpdaterExe}');
  ExePath := ExpandConstant('{tmp}\{#UpdaterExe}');
  RunRecommend(ExePath);

  CompPage := CreateInputOptionPage(wpSelectTasks,
    'Components', 'Choose which AI components to install for your hardware.',
    'Selected components download after the core files are copied. You can change this any time ' +
    'from VideoJaNai''s App Settings.',
    False, False);

  // TensorRT: optional and off by default where the built-in CUDA kernels run (RTX 30 and newer;
  // only custom models they can't run need it), required for CUDA on RTX 20 / GTX 16 series, where
  // it's checked by default (TensorRtDefault).
  if HasNvidia and NativeGpu then
  begin
    trtLabel := 'TensorRT engines (optional) - only needed for custom models the built-in CUDA kernels can''t run';
    if TrtSize <> '' then
      trtLabel := trtLabel + ' (~' + TrtSize + ')';
  end
  else if HasNvidia then
    trtLabel := 'TensorRT engines - required for NVIDIA upscaling on ' + GpuName +
                ' (RTX 20 / GTX 16 series); without it upscaling uses DirectML'
  else if TooOldGpu <> '' then
    trtLabel := 'TensorRT engines - require an NVIDIA GeForce RTX 20 / GTX 16 series or newer GPU (your ' +
                TooOldGpu + ' uses the built-in DirectML engine)'
  else
    trtLabel := 'TensorRT engines - require an NVIDIA GPU (your GPU uses the built-in DirectML engine)';
  CompPage.Add(trtLabel);
  CompPage.Add('RIFE frame interpolation models');

  // TensorRT components apply to NVIDIA GPUs only; non-NVIDIA GPUs use the built-in DirectML
  // engine (no downloadable component), so disable and uncheck the TensorRT option for them.
  // Unticking it where it's on by default (RTX 20 / GTX 16 series) declines TensorRT (see
  // CurStepChanged). The default follows the install folder (TensorRtDefault: CurPageChanged;
  // ssInstall for a silent setup): an install that has TensorRT keeps it ticked, one that turned it
  // down starts unticked. Ticking it installs TensorRT and takes the decline back (the updater's
  // --install does).
  CompPage.Values[0] := HasNvidia and not NativeGpu;
  CompPage.CheckListBox.ItemEnabled[0] := HasNvidia;
  CompPage.Values[1] := True;
end;

// Install the comma-separated packs in CSV via the installed updater. Updates the visible status
// label per pack (downloads are large). Returns the count that failed.
function InstallPacks(Csv: String): Integer;
var
  ExePath, pack: String;
  comma, rc: Integer;
begin
  Result := 0;
  ExePath := ExpandConstant('{app}\{#UpdaterExe}');
  Csv := Trim(Csv);
  while Csv <> '' do
  begin
    comma := Pos(',', Csv);
    if comma > 0 then
    begin
      pack := Copy(Csv, 1, comma - 1);
      Csv := Copy(Csv, comma + 1, Length(Csv) - comma);
    end
    else
    begin
      pack := Csv;
      Csv := '';
    end;
    pack := Trim(pack);
    if pack = '' then
      Continue;
    WizardForm.StatusLabel.Caption := 'Downloading component: ' + pack + ' (this may take a few minutes)...';
    WizardForm.Refresh;
    if not Exec(ExePath, '--install ' + pack, ExpandConstant('{app}'),
                SW_HIDE, ewWaitUntilTerminated, rc) or (rc <> 0) then
      Result := Result + 1;
  end;
end;

// The install directory is known once the Components page shows (it follows the directory page,
// shown or skipped): the TensorRT default for it (an earlier decline, a TensorRT it has). Read again
// only when the directory changed, so the user's own tick stays when they go back and forth.
procedure CurPageChanged(CurPageID: Integer);
var
  Dir: String;
begin
  if CurPageID <> CompPage.ID then
    Exit;
  Dir := ExpandConstant('{app}');
  if Dir = DeclineReadFor then
    Exit;
  DeclineReadFor := Dir;
  CompPage.Values[0] := TensorRtDefault(Dir);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  failed, rc: Integer;
begin
  // A silent setup (/SILENT, /VERYSILENT) shows no pages: the TensorRT default for this folder,
  // read before the files are copied, so an update keeps the TensorRT it has (and installs none on
  // RTX 30 and newer otherwise) and doesn't clear a decline.
  if (CurStep = ssInstall) and WizardSilent then
    CompPage.Values[0] := TensorRtDefault(ExpandConstant('{app}'));
  if CurStep <> ssPostInstall then
    Exit;

  // Mark this copy as installed by setup before the updater first runs in it: the updater keeps the
  // plain shared-store ref id (videojanai, which [UninstallRun] drops) for a copy with this marker or
  // an unins???.exe whose folder this setup's uninstall entry (HKCU ...\Uninstall\<AppId>_is1,
  // InstallLocation) names or that has no entry yet, and a per-copy id for any other copy (the
  // portable package, or a copy of this folder elsewhere). The marker covers any point where the
  // uninstaller isn't written yet. [UninstallDelete] removes it with the folder.
  SaveStringToFile(ExpandConstant('{app}\installed-by-setup.txt'),
    'Installed by the VideoJaNai setup. VideoJaNaiUpdater reads this file; keep it.' + #13#10, False);

  // Re-detect from the now-installed updater: network may be available now even if it wasn't at
  // wizard start, giving authoritative GPU-matched pack names.
  RunRecommend(ExpandConstant('{app}\{#UpdaterExe}'));

  failed := 0;
  if CompPage.Values[0] and (TrtPacks <> '') then
    failed := failed + InstallPacks(TrtPacks)
  else if HasNvidia and not NativeGpu and not CompPage.Values[0] then
    // TensorRT unticked where it's on by default: remember it, so the app's first start and its
    // updates don't install it (on RTX 30 and newer it's off by default, nothing to remember)
    Exec(ExpandConstant('{app}\{#UpdaterExe}'), '--decline tensorrt', ExpandConstant('{app}'),
         SW_HIDE, ewWaitUntilTerminated, rc);
  if CompPage.Values[1] and (RifePack <> '') then
    failed := failed + InstallPacks(RifePack);

  WizardForm.StatusLabel.Caption := '';
  if failed > 0 then
    MsgBox('Some components could not be downloaded (you may be offline). VideoJaNai will still ' +
           'open; use App Settings later to finish installing them.',
           mbInformation, MB_OK);
end;
