[Setup]
AppId={{83B4FC85-8912-4A15-B0D0-D9C876C38910}
AppName=Zapret Portable
AppVersion={#GetFileVersion(Payload + "\ZapretPortable.exe")}
AppVerName=Zapret Portable {#AppSemver}
AppPublisher=x_b0dya_x
VersionInfoVersion={#GetFileVersion(Payload + "\ZapretPortable.exe")}
VersionInfoTextVersion={#AppSemver}
VersionInfoProductTextVersion={#AppSemver}
VersionInfoDescription=Установка Zapret Portable
VersionInfoProductName=Zapret Portable
DefaultDirName={autopf}\Zapret Portable
DisableDirPage=no
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
SetupIconFile={#Artwork}\Setup.ico
WizardStyle=modern dynamic
WizardSmallImageFile={#Artwork}\header.png
WizardImageFile={#Artwork}\panel.png
DisableWelcomePage=yes
UninstallDisplayIcon={app}\ZapretPortable.exe
AppMutex=Local\FlowsealPortable-Launcher
CloseApplications=no
RestartApplications=no
Compression=lzma2
SolidCompression=yes
OutputDir={#Output}
OutputBaseFilename={#BaseName}
UsePreviousTasks=no
AllowNetworkDrive=no
AllowUNCPath=no

[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"

[Messages]
SetupWindowTitle=Установка %1
WizardSelectDir=Папка установки
SelectDirDesc=Куда установить [name]?
SelectDirLabel3=Папка для файлов программы
SelectDirBrowseLabel=Оставьте предложенную папку или нажмите «Обзор», чтобы выбрать другую.
WizardSelectTasks=Автозапуск и ярлык
SelectTasksDesc=Как вы хотите запускать Zapret Portable?
SelectTasksLabel2=Если включить автозапуск, программа будет открываться в трее. Этот выбор можно изменить в настройках.
ReadyLabel1=Всё готово для установки [name].
ReadyLabel2a=Проверьте выбранные параметры и нажмите «Установить».
FinishedHeadingLabel=[name] установлен
FinishedLabel=Откройте программу и нажмите «Старт». [name] подберёт вариант подключения.
FinishedLabelNoIcons=Откройте программу и нажмите «Старт». [name] подберёт вариант подключения.
ClickFinish=Нажмите «Завершить», чтобы закрыть это окно.

[Tasks]
Name: "startup"; Description: "Запускать в трее при входе в Windows"; GroupDescription: "Запуск программы"
Name: "desktop"; Description: "Создать ярлык на рабочем столе"; GroupDescription: "Ярлыки"; Flags: unchecked

[Files]
Source: "{#Payload}\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{autoprograms}\Zapret Portable"; Filename: "{app}\ZapretPortable.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\Zapret Portable"; Filename: "{app}\ZapretPortable.exe"; WorkingDir: "{app}"; Tasks: desktop

[Run]
Filename: "{app}\ZapretPortable.exe"; Parameters: "--setup-startup-on"; Tasks: startup; Flags: runascurrentuser waituntilterminated
Filename: "{app}\ZapretPortable.exe"; Parameters: "--setup-startup-off"; Tasks: not startup; Flags: runascurrentuser waituntilterminated
Filename: "{app}\ZapretPortable.exe"; Description: "Открыть Zapret Portable"; Flags: postinstall runascurrentuser nowait skipifsilent

[UninstallRun]
Filename: "{app}\ZapretPortable.exe"; Parameters: "--remove-startup"; Flags: skipifdoesntexist waituntilterminated; RunOnceId: "RemoveZapretStartup"

[Code]

var
  PurgeData, CleanupFailed: Boolean;

function AttributesOf(Path: String): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function PlainDirectory(Path: String): Boolean;
var
  Parent: String;
begin
  Result := False;
  repeat
    if (AttributesOf(Path) and $410) <> $10 then Exit;
    Parent := ExtractFileDir(Path);
    if Parent = Path then Break;
    Path := Parent;
  until Length(Path) <= 3;
  Result := True;
end;

function InitializeUninstall(): Boolean;
var
  Dialog: TSetupForm;
  Opt: TNewCheckBox;
  Info: TNewStaticText;
  Next, Back: TNewButton;
begin
  Result := False;
  PurgeData := False;
  if FileExists(ExpandConstant('{pf64}\Flowseal Portable DNS\adapter.txt')) or
     FileExists(ExpandConstant('{localappdata}\FlowsealPortable\dns-override.txt')) then begin
    SuppressibleMsgBox('Сначала верните прежний DNS через Zapret Portable и нажмите «Выход». Затем повторите удаление.', mbError, MB_OK, IDOK);
    Exit;
  end;
  if UninstallSilent then begin Result := True; Exit; end;
  Dialog := CreateCustomForm(ScaleX(500), ScaleY(164), False, True);
  try
    Dialog.Caption := 'Удаление Zapret Portable';
    Opt := TNewCheckBox.Create(Dialog);
    Opt.Parent := Dialog;
    Opt.SetBounds(ScaleX(16), ScaleY(12), ScaleX(470), ScaleY(28));
    Opt.Caption := 'Удалить также настройки, профили, историю и пользовательские списки';
    Opt.Checked := False;
    Info := TNewStaticText.Create(Dialog);
    Info.Parent := Dialog;
    Info.AutoSize := False;
    Info.WordWrap := True;
    Info.SetBounds(ScaleX(16), ScaleY(48), ScaleX(466), ScaleY(62));
    Info.Caption := 'Выбор касается только этой копии. По умолчанию данные сохраняются. Для повторной установки понадобится пустая папка. Резервные копии останутся на диске.';
    Next := TNewButton.Create(Dialog);
    Next.Parent := Dialog;
    Next.SetBounds(ScaleX(244), ScaleY(120), ScaleX(116), ScaleY(28));
    Next.Caption := 'Продолжить';
    Next.ModalResult := mrOk;
    Back := TNewButton.Create(Dialog);
    Back.Parent := Dialog;
    Back.SetBounds(ScaleX(368), ScaleY(120), ScaleX(116), ScaleY(28));
    Back.Caption := 'Отмена';
    Back.Cancel := True;
    Back.ModalResult := mrCancel;
    Result := Dialog.ShowModal = mrOk;
    PurgeData := Result and Opt.Checked;
  finally
    Dialog.Free;
  end;
end;

procedure RemoveKnown(Dir, Name: String);
var
  Path: String;
begin
  Path := AddBackslash(Dir) + Name;
  if not FileExists(Path) then Exit;
  if not PlainDirectory(Dir) or ((AttributesOf(Path) and $410) <> 0) then begin
    CleanupFailed := True;
    Exit;
  end;
  if not DeleteFile(Path) then CleanupFailed := True;
end;

function KnownHistory(Name: String): Boolean;
var
  I: Integer;
  Tail, Mode: String;
begin
  Result := False;
  if Length(Name) < 68 then Exit;
  for I := 1 to 64 do
    if Pos(Name[I], '0123456789ABCDEF') = 0 then Exit;
  Tail := Copy(Name, 65, Length(Name));
  if Copy(Tail, 1, 1) = '-' then begin
    Delete(Tail, 1, 1);
    if Pos(Copy(Tail, 1, 1), '0123456789') = 0 then Exit;
    while (Length(Tail) > 0) and (Pos(Copy(Tail, 1, 1), '0123456789') > 0) do Delete(Tail, 1, 1);
  end;
  if Copy(Tail, 1, 4) = '.v4.' then Delete(Tail, 1, 3);
  Result := (Tail = '.txt') or (Tail = '.ranking.txt');
  if Copy(Tail, 1, 7) <> '.stats-' then Exit;
  Mode := Copy(Tail, 8, Length(Tail));
  StringChangeEx(Mode, '-локальный-DoH.txt', '-DoH.txt', False);
  Result := (Mode = 'DNS-Windows.txt') or (Mode = 'Cloudflare-DoH.txt') or
    (Mode = 'Google-Public-DNS-DoH.txt') or (Mode = 'Quad9-DoH.txt');
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Data, History, Engine: String;
  Entry: TFindRec;
begin
  if (Step <> usPostUninstall) or not PurgeData then Exit;
  Data := ExpandConstant('{app}\FlowsealPortable');
  Engine := ExpandConstant('{app}\flowseal');
  History := Data + '\history-1.0.7';
  if PlainDirectory(History) then begin
    if FindFirst(History + '\*.txt', Entry) then
    try
      repeat
        if KnownHistory(Entry.Name) then RemoveKnown(History, Entry.Name);
      until not FindNext(Entry);
    finally
      FindClose(Entry);
    end;
    if PlainDirectory(History) then RemoveDir(History);
  end;
  RemoveKnown(Data, 'profiles.xml');
  RemoveKnown(Data, 'theme.txt');
  RemoveKnown(Data, 'games.txt');
  RemoveKnown(Data, 'confirm-exit.txt');
  RemoveKnown(Data, 'ranking-mode.txt');
  RemoveKnown(Data, 'usage-30.txt');
  RemoveKnown(Data, 'auto-alt.txt');
  RemoveKnown(Data, 'auto-doh.txt');
  RemoveKnown(Data, 'events.txt');
  RemoveKnown(Data, 'logon.txt');
  RemoveKnown(Data, 'startup.txt');
  RemoveKnown(Data, 'dns-choice.txt');
  RemoveKnown(Data, 'resolver.txt');
  RemoveKnown(Data, 'update-day.txt');
  RemoveKnown(Data, 'available-version.txt');
  RemoveKnown(Data, 'notice-day.txt');
  RemoveKnown(Engine, 'last-run.log');
  RemoveKnown(Engine + '\lists', 'ipset-exclude-user.txt');
  RemoveKnown(Engine + '\lists', 'list-exclude-user.txt');
  RemoveKnown(Engine + '\lists', 'list-general-user.txt');
  RemoveKnown(Engine + '\utils', 'youtube_ws.enabled');
  if PlainDirectory(Engine + '\lists') then RemoveDir(Engine + '\lists');
  if PlainDirectory(Engine + '\utils') then RemoveDir(Engine + '\utils');
  if PlainDirectory(Engine) then RemoveDir(Engine);
  if PlainDirectory(Data) then RemoveDir(Data);
  if CleanupFailed then MsgBox('Часть данных осталась в папке программы. Проверьте её содержимое.', mbInformation, MB_OK);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Entry: TFindRec;
  Dir: String;
begin
  Result := '';
  Dir := ExpandConstant('{app}');
  if DirExists(Dir) and FindFirst(AddBackslash(Dir) + '*', Entry) then
  try
    repeat
      if (Entry.Name <> '.') and (Entry.Name <> '..') then begin
        Result := 'Выберите пустую папку. Для обновления уже установленной программы откройте её настройки.';
        Break;
      end;
    until not FindNext(Entry);
  finally
    FindClose(Entry);
  end;
end;
