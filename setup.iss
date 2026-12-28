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
