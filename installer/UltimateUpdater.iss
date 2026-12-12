; Ultimate Updater installer (Inno Setup).
; Built by build.bat, which passes /DAppVersion. The version lives in the csproj only.
;
; There are two ways to end up with the app, chosen on the mode page right after Welcome: a standard
; installation (per-machine or per-user, Start menu entry, uninstaller, updates in place) or a
; portable copy: one self-contained file dropped into a folder the user picks, with nothing else
; written to this PC. Everything downstream reads IsPortableMode in [Code].

; The elevated Setup runs from a temp folder; that is safe only with the DLL preloading
; protection of Inno Setup 6.3 and later.
#if Ver < EncodeVer(6,3,0)
  #error Inno Setup 6.3 or later is required
#endif

#ifndef AppVersion
  #error AppVersion is not set: compile through build.bat, which passes /DAppVersion
#endif

#define AppName "Ultimate Updater"
#define AppPublisher "BGCoding"
#define AppExeName "UltimateUpdater.exe"
; Same fixed name build.bat gives the standalone portable download, so both routes to a portable
; copy end up with an identically-named, recognisable file.
#define PortableExeName "UltimateUpdater.exe"
#define AppUrl "https://github.com/wbgcoding/UltimateUpdater"

; An installed copy takes the non-extracting publish (the exe plus WPF's native DLLs beside it); portable
; mode keeps the self-extracting single file above, so it stays one file.
#define InstallStageX64 AddBackslash(SourcePath) + "..\build\publish\installer-win-x64\"
#define InstallStageArm64 AddBackslash(SourcePath) + "..\build\publish\installer-win-arm64\"

; Size of what actually gets installed, read from the real payload at compile time so the figure can
; never drift from what ships: the exe plus every DLL of the installer stage. Exactly one architecture is
; installed and they differ by a few MB, so the larger one is the honest estimate (portable mode then
; over-reports slightly). See ExtraDiskSpaceRequired.
#sub AddStageFile
  #expr StageTotal = StageTotal + FileSize(StageCurrentDir + FindGetFileName(StageFindHandle))
#endsub
#define StageTotal 0
#define StageFindHandle 0
#define StageFindResult 0
#sub SumStageDir
  #expr StageTotal = FileSize(StageCurrentDir + "UltimateUpdater.exe")
  #expr StageFindHandle = FindFirst(StageCurrentDir + "*.dll", 0)
  #for {StageFindResult = StageFindHandle; StageFindResult; StageFindResult = FindNext(StageFindHandle)} AddStageFile
  #if StageFindHandle
    #expr FindClose(StageFindHandle)
  #endif
#endsub
#define StageCurrentDir InstallStageX64
#call SumStageDir
#define PayloadSize StageTotal
#define StageCurrentDir InstallStageArm64
#call SumStageDir
#if StageTotal > PayloadSize
  #define PayloadSize StageTotal
#endif
#if PayloadSize < 0
  #define PayloadSize 0
#endif

[Setup]
; AppId stays exactly as it was under the old name, on purpose: Inno keys an existing installation
; to this GUID, not to AppName, so an existing install upgrades in place instead of leaving a
; duplicate Programs-and-Features entry behind. Never regenerate this for a rename alone.
AppId={{8C4F2A91-3B7D-4E5A-9C21-6D8E4F1B2A73}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppCopyright=© 2026 BGCoding
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
VersionInfoVersion={#AppVersion}

DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
AllowNoIcons=yes

; Always show the folder page. The default (auto) SKIPS it once a previous install is detected and
; reuses that folder, which is exactly why picking a folder for a portable copy appeared to do nothing
; after the app had been installed once. Portable must always be able to choose where its file goes.
DisableDirPage=no

; Reuse the folder of an existing installation when Setup runs with no wizard at all: the app's own
; self-updater runs it silently, so nothing else can supply the folder there.
UsePreviousAppDir=yes

; Updating an existing installation is the normal case, and the folder page is prefilled with the
; folder that installation really lives in (see CurPageChanged), so the "directory already exists"
; question has nothing left to warn about. Portable would hit it on every single run too: its default
; is the folder Setup was started from, which by definition exists. And no question asked here can be
; answered on the silent self-update path.
DirExistsWarning=no

; A portable copy leaves nothing behind: no uninstaller files beside the exe, no Programs and Features
; entry. Both directives take a scripted boolean expression, evaluated when the install actually runs,
; so they follow the choice made on the mode page.
Uninstallable=not IsPortableMode
CreateUninstallRegKey=not IsPortableMode

; The user picks per-machine or per-user; nothing is elevated unless per-machine is chosen.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog

; The language comes from the Windows display language, never from a picker: Inno shows that picker before any
; script runs, so a script cannot raise it above other windows. Every language entry below stays available.
ShowLanguageDialog=no
LanguageDetectionMethod=uilanguage
OutputDir=..\dist
; No space in the artifact name: it ends up in release URLs and on command lines.
OutputBaseFilename=UltimateUpdater-Setup-{#AppVersion}
SetupIconFile=..\src\UltimateUpdater\Assets\app.ico
UninstallDisplayIcon={code:GetAppExePath}
UninstallDisplayName={#AppName}

; The payload entries below carry a Check parameter, because which architecture installs is only known
; at run time, and Setup leaves such entries out of its "space required" figure. Declaring the payload
; here gives the wizard and Programs and Features the real size.
#if PayloadSize > 0
ExtraDiskSpaceRequired={#PayloadSize}
UninstallDisplaySize={#PayloadSize}
#endif

; Highest preset Inno offers, and solid so the two architectures' shared bytes are stored once. The
; payload exes are already single-file compressed, so the further gain here is small, but this squeezes
; out what remains without dropping either architecture or the self-contained runtime (compression only, no features cut).
; Eight block threads compress the payload in parallel: about a third of the single-thread compile time for
; a Setup well under one percent larger.
Compression=lzma2/ultra64
LZMAUseSeparateProcess=yes
LZMANumBlockThreads=8
SolidCompression=yes
WizardStyle=modern

; Setup writes an install log, so a failed (silent) install leaves a trace. The self-updater names the
; file itself with /LOG; a run without it logs to "Setup Log <date> #NNN.txt" in the temp folder.
SetupLogging=yes

; Refuse to install on anything older than Windows 10 1809.
MinVersion=10.0.17763
ArchitecturesAllowed=x64compatible arm64
ArchitecturesInstallIn64BitMode=x64compatible arm64

; Updating over a running copy is the normal case: the self-updater does exactly that. Setup closes
; the running app through the Restart Manager so the file replacement works without a reboot.
CloseApplications=yes
CloseApplicationsFilter=*.exe,*.dll
; Must stay "no": the Restart Manager would restart the closed app as soon as the files are copied, before
; the Finish page. The app comes back only through the Finish page's checkbox or the self-updater's
; explicit /RELAUNCH=1.
RestartApplications=no

; LicenseFile carries the MIT text followed by the disclaimer, both on one page the user has to accept
; before continuing.
[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"; LicenseFile: "license.en.txt"
Name: "de"; MessagesFile: "compiler:Languages\German.isl"; LicenseFile: "license.de.txt"
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"; LicenseFile: "license.en.txt"
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"; LicenseFile: "license.en.txt"
Name: "it"; MessagesFile: "compiler:Languages\Italian.isl"; LicenseFile: "license.en.txt"
Name: "ja"; MessagesFile: "compiler:Languages\Japanese.isl"; LicenseFile: "license.en.txt"
Name: "nl"; MessagesFile: "compiler:Languages\Dutch.isl"; LicenseFile: "license.en.txt"
Name: "pl"; MessagesFile: "compiler:Languages\Polish.isl"; LicenseFile: "license.en.txt"
Name: "pt"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"; LicenseFile: "license.en.txt"
Name: "ro"; MessagesFile: "Languages\Romanian.isl"; LicenseFile: "license.en.txt"
Name: "tr"; MessagesFile: "compiler:Languages\Turkish.isl"; LicenseFile: "license.en.txt"
Name: "zh"; MessagesFile: "Languages\ChineseSimplified.isl"; LicenseFile: "license.en.txt"

[CustomMessages]
en.PurgeUserDataPrompt=Also delete your settings, history, backups and logs for this program? This cannot be undone. If you choose No, they stay for a later install.
en.PurgeUserDataSizes=Settings and backups: %1. Logs and caches: %2.
en.PurgeUserDataSettings=Settings and backups: %1.
en.PurgeUserDataLogs=Logs and caches: %1.
en.PurgeUserDataMoved=Your data was moved to another folder. That folder is not deleted and stays as it is.
en.AutostartTask=Start {#AppName} automatically when I sign in to Windows
en.LaunchAfter=Launch {#AppName} now
en.ModeCaption=Installation type
en.ModeDescription=Choose how you would like to set up {#AppName}, then click Next.
en.ModeInstallTitle=Standard installation (recommended)
en.ModeInstallInfo=Creates a Start menu entry and an optional autostart, and keeps itself up to date in place.
en.ModePortableTitle=Portable
en.ModePortableInfo=Places a single, self-contained program file in a folder of your choice. Nothing else is added to this PC.
en.PortableDirDescription=Choose a folder for the portable copy of {#AppName}. Setup suggests a folder of its own next to this installer and places {#PortableExeName} into it. Nothing else is written to this PC.
en.UpdateDirDescription={#AppName} is already installed on this PC and will be updated in the folder shown below. Click Next to continue, or Browse to choose a different folder.
en.BusyPrompt={#AppName} is installing updates right now. Close it anyway and continue?
en.BusyDeclined=Setup stopped because {#AppName} is installing updates right now.
en.UninstallBusyDeclined=Uninstall stopped because {#AppName} is installing updates or cleaning up right now.
en.ElevatedCopyOpen={#AppName} is still running and did not close. It may be running with administrator rights. Close it, then try again.
de.PurgeUserDataPrompt=Auch Ihre Einstellungen, den Verlauf, Sicherungen und Protokolle dieses Programms löschen? Das lässt sich nicht rückgängig machen. Bei Nein bleiben sie für eine spätere Installation erhalten.
de.PurgeUserDataSizes=Einstellungen und Sicherungen: %1. Protokolle und Zwischenspeicher: %2.
de.PurgeUserDataSettings=Einstellungen und Sicherungen: %1.
de.PurgeUserDataLogs=Protokolle und Zwischenspeicher: %1.
de.PurgeUserDataMoved=Ihre Daten wurden in einen anderen Ordner verschoben. Dieser Ordner wird nicht gelöscht und bleibt erhalten.
de.AutostartTask={#AppName} automatisch bei der Windows-Anmeldung starten
de.LaunchAfter={#AppName} jetzt starten
de.ModeCaption=Art der Installation
de.ModeDescription=Wählen Sie, wie {#AppName} eingerichtet werden soll, und klicken Sie auf Weiter.
de.ModeInstallTitle=Standardinstallation (empfohlen)
de.ModeInstallInfo=Legt einen Startmenü-Eintrag und einen optionalen Autostart an und aktualisiert sich selbst an Ort und Stelle.
de.ModePortableTitle=Portabel
de.ModePortableInfo=Legt eine einzelne, eigenständige Programmdatei in einem Ordner Ihrer Wahl ab. Sonst wird nichts auf diesem PC hinzugefügt.
de.PortableDirDescription=Wählen Sie einen Ordner für die portable Version von {#AppName}. Setup schlägt einen eigenen Ordner neben diesem Installationsprogramm vor und legt {#PortableExeName} darin ab. Sonst wird nichts auf diesem PC gespeichert.
de.UpdateDirDescription={#AppName} ist auf diesem PC bereits installiert und wird im unten angezeigten Ordner aktualisiert. Klicken Sie auf Weiter, oder auf Durchsuchen, um einen anderen Ordner zu wählen.
de.BusyPrompt={#AppName} installiert gerade Updates. Trotzdem beenden und fortfahren?
de.BusyDeclined=Die Installation wurde angehalten, weil {#AppName} gerade Updates installiert.
de.UninstallBusyDeclined=Die Deinstallation wurde angehalten, weil {#AppName} gerade Updates installiert oder aufräumt.
de.ElevatedCopyOpen={#AppName} läuft noch und hat sich nicht beendet, möglicherweise mit Administratorrechten. Bitte schließen Sie es und versuchen Sie es dann erneut.
es.PurgeUserDataPrompt=¿Desea eliminar también la configuración, el historial, las copias de seguridad y los registros de este programa? Esta acción no se puede deshacer. Si elige No, se conservarán para una futura instalación.
es.PurgeUserDataSizes=Configuración y copias de seguridad: %1. Registros y cachés: %2.
es.PurgeUserDataSettings=Configuración y copias de seguridad: %1.
es.PurgeUserDataLogs=Registros y cachés: %1.
es.PurgeUserDataMoved=Sus datos se movieron a otra carpeta. Esa carpeta no se elimina y se conserva tal como está.
es.AutostartTask=Iniciar {#AppName} automáticamente al iniciar sesión en Windows
es.LaunchAfter=Iniciar {#AppName} ahora
es.ModeCaption=Tipo de instalación
es.ModeDescription=Elija cómo desea configurar {#AppName} y haga clic en Siguiente.
es.ModeInstallTitle=Instalación estándar (recomendada)
es.ModeInstallInfo=Crea un acceso en el menú Inicio, ofrece el inicio automático y se actualiza en la misma carpeta.
es.ModePortableTitle=Portable
es.ModePortableInfo=Guarda un único archivo de programa autónomo en la carpeta que elija. No se añade nada más a este equipo.
es.PortableDirDescription=Elija una carpeta para la copia portable de {#AppName}. El instalador sugiere una carpeta junto a este instalador y guarda {#PortableExeName} en ella. No se guarda nada más en este equipo.
es.UpdateDirDescription={#AppName} ya está instalado en este equipo y se actualizará en la carpeta que se muestra a continuación. Haga clic en Siguiente para continuar o en Examinar para elegir otra carpeta.
es.BusyPrompt={#AppName} está instalando actualizaciones. ¿Desea cerrarlo de todos modos y continuar?
es.BusyDeclined=Se detuvo la instalación porque {#AppName} está instalando actualizaciones.
es.UninstallBusyDeclined=Se detuvo la desinstalación porque {#AppName} está instalando actualizaciones o realizando una limpieza.
es.ElevatedCopyOpen={#AppName} sigue en ejecución. Es posible que se esté ejecutando con permisos de administrador. Ciérrelo y vuelva a intentarlo.
fr.PurgeUserDataPrompt=Voulez-vous également supprimer les paramètres, l’historique, les sauvegardes et les journaux de ce programme ? Cette action est irréversible. Si vous choisissez Non, ces données seront conservées pour une installation ultérieure.
fr.PurgeUserDataSizes=Paramètres et sauvegardes : %1. Journaux et caches : %2.
fr.PurgeUserDataSettings=Paramètres et sauvegardes : %1.
fr.PurgeUserDataLogs=Journaux et caches : %1.
fr.PurgeUserDataMoved=Vos données ont été déplacées vers un autre dossier. Ce dossier n’est pas supprimé et reste tel quel.
fr.AutostartTask=Démarrer {#AppName} automatiquement à l’ouverture de session Windows
fr.LaunchAfter=Lancer {#AppName} maintenant
fr.ModeCaption=Type d’installation
fr.ModeDescription=Choisissez le mode d’installation de {#AppName}, puis cliquez sur Suivant.
fr.ModeInstallTitle=Installation standard (recommandée)
fr.ModeInstallInfo=Ajoute un raccourci au menu Démarrer, propose le démarrage automatique et se met à jour dans le même dossier.
fr.ModePortableTitle=Portable
fr.ModePortableInfo=Place le programme dans un fichier autonome unique, dans le dossier de votre choix. Aucun autre élément n’est ajouté à ce PC.
fr.PortableDirDescription=Choisissez un dossier pour la copie portable de {#AppName}. L’assistant propose un dossier à côté de cet installateur et y place {#PortableExeName}. Rien d’autre n’est écrit sur ce PC.
fr.UpdateDirDescription={#AppName} est déjà installé sur ce PC et sera mis à jour dans le dossier indiqué ci-dessous. Cliquez sur Suivant pour continuer ou sur Parcourir pour choisir un autre dossier.
fr.BusyPrompt={#AppName} installe actuellement des mises à jour. Voulez-vous quand même le fermer et continuer ?
fr.BusyDeclined=L’installation a été interrompue car {#AppName} installe des mises à jour.
fr.UninstallBusyDeclined=La désinstallation a été interrompue car {#AppName} installe des mises à jour ou effectue un nettoyage.
fr.ElevatedCopyOpen={#AppName} est toujours en cours d’exécution. Il dispose peut-être de droits d’administrateur. Fermez-le, puis réessayez.
it.PurgeUserDataPrompt=Si desidera eliminare anche le impostazioni, la cronologia, i backup e i registri del programma? L’operazione è irreversibile. Se si sceglie No, i dati saranno conservati per un’installazione futura.
it.PurgeUserDataSizes=Impostazioni e backup: %1. Registri e cache: %2.
it.PurgeUserDataSettings=Impostazioni e backup: %1.
it.PurgeUserDataLogs=Registri e cache: %1.
it.PurgeUserDataMoved=I dati sono stati spostati in un’altra cartella. Quella cartella non viene eliminata e resta invariata.
it.AutostartTask=Avvia {#AppName} automaticamente all’accesso a Windows
it.LaunchAfter=Avvia {#AppName} ora
it.ModeCaption=Tipo di installazione
it.ModeDescription=Scegliere come installare {#AppName}, quindi fare clic su Avanti.
it.ModeInstallTitle=Installazione standard (consigliata)
it.ModeInstallInfo=Crea un collegamento nel menu Start, offre l’avvio automatico e si aggiorna nella stessa cartella.
it.ModePortableTitle=Portatile
it.ModePortableInfo=Salva un unico file di programma autonomo nella cartella scelta. Non viene aggiunto altro al PC.
it.PortableDirDescription=Scegliere una cartella per la copia portatile di {#AppName}. Il programma di installazione propone una cartella dedicata accanto al proprio file e vi salva {#PortableExeName}. Non viene scritto altro sul PC.
it.UpdateDirDescription={#AppName} è già installato su questo PC e verrà aggiornato nella cartella indicata di seguito. Fare clic su Avanti per continuare oppure su Sfoglia per scegliere un’altra cartella.
it.BusyPrompt={#AppName} sta installando aggiornamenti. Si desidera comunque chiuderlo e continuare?
it.BusyDeclined=L’installazione è stata interrotta perché {#AppName} sta installando aggiornamenti.
it.UninstallBusyDeclined=La disinstallazione è stata interrotta perché {#AppName} sta installando aggiornamenti o eseguendo una pulizia.
it.ElevatedCopyOpen={#AppName} è ancora in esecuzione. Potrebbe disporre di diritti di amministratore. Chiudere il programma e riprovare.
ja.PurgeUserDataPrompt=このプログラムの設定、履歴、バックアップ、ログも削除しますか？この操作は元に戻せません。「いいえ」を選ぶと、次回のインストールに備えてデータが保持されます。
ja.PurgeUserDataSizes=設定とバックアップ：%1。ログとキャッシュ：%2。
ja.PurgeUserDataSettings=設定とバックアップ：%1。
ja.PurgeUserDataLogs=ログとキャッシュ：%1。
ja.PurgeUserDataMoved=データは別のフォルダーに移動されています。そのフォルダーは削除されず、そのまま残ります。
ja.AutostartTask=Windows へのサインイン時に {#AppName} を自動的に起動する
ja.LaunchAfter=今すぐ {#AppName} を起動する
ja.ModeCaption=インストールの種類
ja.ModeDescription={#AppName} のセットアップ方法を選択し、「次へ」をクリックしてください。
ja.ModeInstallTitle=標準インストール（推奨）
ja.ModeInstallInfo=スタート メニューに項目を追加します。自動起動を設定でき、同じフォルダーで自動的に更新されます。
ja.ModePortableTitle=ポータブル
ja.ModePortableInfo=選択したフォルダーに、単体で動作するプログラム ファイルを 1 つ配置します。この PC にそれ以外の変更は加えません。
ja.PortableDirDescription={#AppName} のポータブル版を保存するフォルダーを選択してください。既定では、このインストーラーと同じ場所に専用フォルダーを作成し、{#PortableExeName} を配置します。この PC にそれ以外の書き込みは行いません。
ja.UpdateDirDescription={#AppName} は既にこの PC にインストールされています。以下のフォルダーで更新します。続行するには「次へ」、別のフォルダーを選ぶには「参照」をクリックしてください。
ja.BusyPrompt={#AppName} は現在、更新プログラムをインストールしています。それでも終了して続行しますか？
ja.BusyDeclined={#AppName} が更新プログラムをインストールしているため、セットアップを中止しました。
ja.UninstallBusyDeclined={#AppName} が更新プログラムのインストールまたはクリーンアップを実行しているため、アンインストールを中止しました。
ja.ElevatedCopyOpen={#AppName} は終了せず、まだ実行中です。管理者権限で実行されている可能性があります。終了してから、もう一度お試しください。
nl.PurgeUserDataPrompt=Wilt u ook de instellingen, geschiedenis, back-ups en logboeken van dit programma verwijderen? Dit kan niet ongedaan worden gemaakt. Als u Nee kiest, blijven ze bewaard voor een volgende installatie.
nl.PurgeUserDataSizes=Instellingen en back-ups: %1. Logboeken en caches: %2.
nl.PurgeUserDataSettings=Instellingen en back-ups: %1.
nl.PurgeUserDataLogs=Logboeken en caches: %1.
nl.PurgeUserDataMoved=Uw gegevens zijn naar een andere map verplaatst. Die map wordt niet verwijderd en blijft ongewijzigd.
nl.AutostartTask={#AppName} automatisch starten wanneer ik me bij Windows aanmeld
nl.LaunchAfter={#AppName} nu starten
nl.ModeCaption=Installatietype
nl.ModeDescription=Kies hoe u {#AppName} wilt installeren en klik op Volgende.
nl.ModeInstallTitle=Standaardinstallatie (aanbevolen)
nl.ModeInstallInfo=Maakt een snelkoppeling in het menu Start, biedt automatisch opstarten aan en werkt zichzelf bij in dezelfde map.
nl.ModePortableTitle=Draagbaar
nl.ModePortableInfo=Plaatst één zelfstandig programmabestand in een map naar keuze. Er wordt verder niets aan deze pc toegevoegd.
nl.PortableDirDescription=Kies een map voor de draagbare versie van {#AppName}. Het installatieprogramma stelt een eigen map naast dit installatieprogramma voor en plaatst daarin {#PortableExeName}. Er wordt verder niets naar deze pc geschreven.
nl.UpdateDirDescription={#AppName} is al op deze pc geïnstalleerd en wordt bijgewerkt in de onderstaande map. Klik op Volgende om door te gaan of op Bladeren om een andere map te kiezen.
nl.BusyPrompt={#AppName} installeert momenteel updates. Wilt u het programma toch sluiten en doorgaan?
nl.BusyDeclined=De installatie is gestopt omdat {#AppName} updates installeert.
nl.UninstallBusyDeclined=De verwijdering is gestopt omdat {#AppName} updates installeert of aan het opschonen is.
nl.ElevatedCopyOpen={#AppName} is nog actief. Mogelijk wordt het met beheerdersrechten uitgevoerd. Sluit het programma en probeer het opnieuw.
pl.PurgeUserDataPrompt=Czy usunąć także ustawienia, historię, kopie zapasowe i dzienniki tego programu? Tej czynności nie można cofnąć. Wybranie opcji Nie zachowa te dane do następnej instalacji.
pl.PurgeUserDataSizes=Ustawienia i kopie zapasowe: %1. Dzienniki i pamięci podręczne: %2.
pl.PurgeUserDataSettings=Ustawienia i kopie zapasowe: %1.
pl.PurgeUserDataLogs=Dzienniki i pamięci podręczne: %1.
pl.PurgeUserDataMoved=Twoje dane zostały przeniesione do innego folderu. Ten folder nie zostanie usunięty i pozostanie bez zmian.
pl.AutostartTask=Uruchamiaj {#AppName} automatycznie po zalogowaniu do systemu Windows
pl.LaunchAfter=Uruchom teraz {#AppName}
pl.ModeCaption=Typ instalacji
pl.ModeDescription=Wybierz sposób instalacji {#AppName}, a następnie kliknij przycisk Dalej.
pl.ModeInstallTitle=Instalacja standardowa (zalecana)
pl.ModeInstallInfo=Dodaje skrót do menu Start, umożliwia automatyczne uruchamianie i aktualizuje program w tym samym folderze.
pl.ModePortableTitle=Wersja przenośna
pl.ModePortableInfo=Zapisuje jeden samodzielny plik programu w wybranym folderze. Nic więcej nie zostanie dodane na tym komputerze.
pl.PortableDirDescription=Wybierz folder dla przenośnej kopii {#AppName}. Instalator proponuje osobny folder obok tego instalatora i zapisuje w nim plik {#PortableExeName}. Na tym komputerze nie zapisze niczego więcej.
pl.UpdateDirDescription={#AppName} jest już zainstalowany na tym komputerze i zostanie zaktualizowany w folderze wskazanym poniżej. Kliknij Dalej, aby kontynuować, lub Przeglądaj, aby wybrać inny folder.
pl.BusyPrompt={#AppName} instaluje teraz aktualizacje. Czy mimo to zamknąć program i kontynuować?
pl.BusyDeclined=Instalacja została przerwana, ponieważ {#AppName} instaluje aktualizacje.
pl.UninstallBusyDeclined=Dezinstalacja została przerwana, ponieważ {#AppName} instaluje aktualizacje lub wykonuje czyszczenie.
pl.ElevatedCopyOpen={#AppName} nadal działa. Być może uruchomiono go z uprawnieniami administratora. Zamknij program i spróbuj ponownie.
pt.PurgeUserDataPrompt=Deseja excluir também as configurações, o histórico, os backups e os logs deste programa? Essa ação não pode ser desfeita. Se selecionar Não, os dados serão mantidos para uma instalação futura.
pt.PurgeUserDataSizes=Configurações e backups: %1. Logs e caches: %2.
pt.PurgeUserDataSettings=Configurações e backups: %1.
pt.PurgeUserDataLogs=Logs e caches: %1.
pt.PurgeUserDataMoved=Os seus dados foram movidos para outra pasta. Essa pasta não é excluída e permanece como está.
pt.AutostartTask=Iniciar {#AppName} automaticamente ao entrar no Windows
pt.LaunchAfter=Iniciar {#AppName} agora
pt.ModeCaption=Tipo de instalação
pt.ModeDescription=Escolha como deseja configurar {#AppName} e clique em Avançar.
pt.ModeInstallTitle=Instalação padrão (recomendada)
pt.ModeInstallInfo=Cria um atalho no menu Iniciar, oferece a opção de iniciar automaticamente e se atualiza na mesma pasta.
pt.ModePortableTitle=Portátil
pt.ModePortableInfo=Salva um único arquivo de programa independente na pasta escolhida. Nada mais é adicionado a este computador.
pt.PortableDirDescription=Escolha uma pasta para a versão portátil de {#AppName}. O instalador sugere uma pasta própria ao lado deste instalador e salva {#PortableExeName} nela. Nada mais é gravado neste computador.
pt.UpdateDirDescription={#AppName} já está instalado neste computador e será atualizado na pasta indicada abaixo. Clique em Avançar para continuar ou em Procurar para escolher outra pasta.
pt.BusyPrompt={#AppName} está instalando atualizações neste momento. Deseja fechar o programa mesmo assim e continuar?
pt.BusyDeclined=A instalação foi interrompida porque {#AppName} está instalando atualizações.
pt.UninstallBusyDeclined=A desinstalação foi interrompida porque {#AppName} está instalando atualizações ou executando uma limpeza.
pt.ElevatedCopyOpen={#AppName} ainda está em execução. O programa pode estar sendo executado com permissões de administrador. Feche o programa e tente novamente.
ro.PurgeUserDataPrompt=Doriți să ștergeți și setările, istoricul, copiile de rezervă și jurnalele acestui program? Această acțiune nu poate fi anulată. Dacă alegeți Nu, datele vor fi păstrate pentru o instalare ulterioară.
ro.PurgeUserDataSizes=Setări și copii de rezervă: %1. Jurnale și fișiere din cache: %2.
ro.PurgeUserDataSettings=Setări și copii de rezervă: %1.
ro.PurgeUserDataLogs=Jurnale și fișiere din cache: %1.
ro.PurgeUserDataMoved=Datele dvs. au fost mutate într-un alt dosar. Acel dosar nu este șters și rămâne neschimbat.
ro.AutostartTask=Pornește {#AppName} automat când mă conectez la Windows
ro.LaunchAfter=Pornește {#AppName} acum
ro.ModeCaption=Tipul instalării
ro.ModeDescription=Alegeți cum doriți să instalați {#AppName}, apoi faceți clic pe Continuă.
ro.ModeInstallTitle=Instalare standard (recomandată)
ro.ModeInstallInfo=Adaugă o comandă rapidă în meniul Start, oferă pornire automată opțională și se actualizează în același dosar.
ro.ModePortableTitle=Portabilă
ro.ModePortableInfo=Salvează un singur fișier de program autonom în dosarul ales. Nu adaugă nimic altceva pe acest PC.
ro.PortableDirDescription=Alegeți un dosar pentru copia portabilă a programului {#AppName}. Programul de instalare propune un dosar separat lângă acest instalator și salvează în el fișierul {#PortableExeName}. Nu se scrie nimic altceva pe acest PC.
ro.UpdateDirDescription={#AppName} este deja instalat pe acest PC și va fi actualizat în dosarul afișat mai jos. Faceți clic pe Continuă pentru a continua sau pe Explorează pentru a alege alt dosar.
ro.BusyPrompt={#AppName} instalează actualizări chiar acum. Doriți totuși să închideți programul și să continuați?
ro.BusyDeclined=Instalarea a fost oprită deoarece {#AppName} instalează actualizări.
ro.UninstallBusyDeclined=Dezinstalarea a fost oprită deoarece {#AppName} instalează actualizări sau efectuează o curățare.
ro.ElevatedCopyOpen={#AppName} rulează în continuare. Este posibil să ruleze cu drepturi de administrator. Închideți programul și încercați din nou.
tr.PurgeUserDataPrompt=Bu programın ayarları, geçmişi, yedekleri ve günlükleri de silinsin mi? Bu işlem geri alınamaz. Hayır’ı seçerseniz bu veriler daha sonraki bir kurulum için saklanır.
tr.PurgeUserDataSizes=Ayarlar ve yedekler: %1. Günlükler ve önbellekler: %2.
tr.PurgeUserDataSettings=Ayarlar ve yedekler: %1.
tr.PurgeUserDataLogs=Günlükler ve önbellekler: %1.
tr.PurgeUserDataMoved=Verileriniz başka bir klasöre taşındı. Bu klasör silinmez ve olduğu gibi kalır.
tr.AutostartTask=Windows’ta oturum açtığımda {#AppName} otomatik olarak başlatılsın
tr.LaunchAfter={#AppName} şimdi başlatılsın
tr.ModeCaption=Kurulum türü
tr.ModeDescription={#AppName} için bir kurulum türü seçin, ardından Sonraki’ye tıklayın.
tr.ModeInstallTitle=Standart kurulum (önerilen)
tr.ModeInstallInfo=Başlat menüsüne bir kısayol ekler, isteğe bağlı otomatik başlatma sunar ve aynı klasörde kendini günceller.
tr.ModePortableTitle=Taşınabilir
tr.ModePortableInfo=Seçtiğiniz klasöre tek başına çalışabilen bir program dosyası yerleştirir. Bu bilgisayara başka bir şey eklenmez.
tr.PortableDirDescription={#AppName} uygulamasının taşınabilir kopyası için bir klasör seçin. Kurulum, bu yükleyicinin yanında ayrı bir klasör önerir ve {#PortableExeName} dosyasını oraya yerleştirir. Bu bilgisayara başka bir şey yazılmaz.
tr.UpdateDirDescription={#AppName} bu bilgisayarda zaten kurulu ve aşağıdaki klasörde güncellenecek. Devam etmek için Sonraki’ye, başka bir klasör seçmek için Göz at’a tıklayın.
tr.BusyPrompt={#AppName} şu anda güncellemeleri yüklüyor. Yine de program kapatılıp devam edilsin mi?
tr.BusyDeclined={#AppName} güncellemeleri yüklediği için kurulum durduruldu.
tr.UninstallBusyDeclined={#AppName} güncellemeleri yüklediği veya temizlik yaptığı için kaldırma işlemi durduruldu.
tr.ElevatedCopyOpen={#AppName} hâlâ çalışıyor. Yönetici yetkileriyle çalışıyor olabilir. Programı kapatıp yeniden deneyin.
zh.PurgeUserDataPrompt=是否同时删除此程序的设置、历史记录、备份和日志？此操作无法撤销。如果选择“否”，这些数据将保留，以便日后重新安装时使用。
zh.PurgeUserDataSizes=设置和备份：%1。日志和缓存：%2。
zh.PurgeUserDataSettings=设置和备份：%1。
zh.PurgeUserDataLogs=日志和缓存：%1。
zh.PurgeUserDataMoved=您的数据已移动到另一个文件夹。该文件夹不会被删除，将保持原样。
zh.AutostartTask=登录 Windows 时自动启动 {#AppName}
zh.LaunchAfter=立即启动 {#AppName}
zh.ModeCaption=安装类型
zh.ModeDescription=请选择 {#AppName} 的安装方式，然后单击“下一步”。
zh.ModeInstallTitle=标准安装（推荐）
zh.ModeInstallInfo=在“开始”菜单中添加快捷方式，可选择自动启动，并在原文件夹中自动更新。
zh.ModePortableTitle=便携版
zh.ModePortableInfo=将一个可独立运行的程序文件放入您选择的文件夹。不会向此电脑添加其他内容。
zh.PortableDirDescription=请选择保存 {#AppName} 便携版的文件夹。安装程序建议在本安装程序所在的位置创建单独的文件夹，并将 {#PortableExeName} 放入其中。不会向此电脑写入其他内容。
zh.UpdateDirDescription=此电脑已安装 {#AppName}，将在下方显示的文件夹中进行更新。单击“下一步”继续，或单击“浏览”选择其他文件夹。
zh.BusyPrompt={#AppName} 正在安装更新。仍要关闭程序并继续吗？
zh.BusyDeclined=由于 {#AppName} 正在安装更新，安装已停止。
zh.UninstallBusyDeclined=由于 {#AppName} 正在安装更新或执行清理，卸载已停止。
zh.ElevatedCopyOpen={#AppName} 尚未关闭，可能正在以管理员权限运行。请关闭程序后重试。

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "autostart"; Description: "{cm:AutostartTask}"; Flags: unchecked

[Files]
; The published single-file exe for the architecture being installed, taken from the build stage.
; dist\ deliberately holds only the x64 portable exe and this Setup, so the arm64 build is sourced
; from build\publish\ instead of from dist\ (build.bat). The name it lands under depends on the mode
; chosen on the early wizard page (see GetExeName in [Code]): the installed copy keeps the plain exe
; name, the portable copy gets the same fixed, recognisable name the standalone download uses. In
; portable mode this one file is the entire installation: it goes straight into the chosen folder,
; with no subfolder and no uninstaller (Uninstallable above).
;
; Install mode takes the non-extracting publish: the exe plus WPF's native DLLs beside it, so nothing is
; unpacked into a folder the unelevated user owns. Portable mode keeps the self-extracting single file,
; because it must stay one file and a portable copy self-updates by swapping that file alone. The
; installer stage also holds the .pdb (absolute source paths), so only the exe and the DLLs are listed.
Source: "..\build\publish\win-x64\UltimateUpdater.exe"; DestDir: "{app}"; DestName: "{code:GetExeName}"; \
    Check: IsPortableMode and (not IsArm64); Flags: ignoreversion
Source: "..\build\publish\win-arm64\UltimateUpdater.exe"; DestDir: "{app}"; DestName: "{code:GetExeName}"; \
    Check: IsPortableMode and IsArm64; Flags: ignoreversion
Source: "..\build\publish\installer-win-x64\UltimateUpdater.exe"; DestDir: "{app}"; DestName: "{code:GetExeName}"; \
    Check: (not IsPortableMode) and (not IsArm64); Flags: ignoreversion; AfterInstall: WriteInstalledMarker
Source: "..\build\publish\installer-win-x64\*.dll"; DestDir: "{app}"; \
    Check: (not IsPortableMode) and (not IsArm64); Flags: ignoreversion
Source: "..\build\publish\installer-win-arm64\UltimateUpdater.exe"; DestDir: "{app}"; DestName: "{code:GetExeName}"; \
    Check: (not IsPortableMode) and IsArm64; Flags: ignoreversion; AfterInstall: WriteInstalledMarker
Source: "..\build\publish\installer-win-arm64\*.dll"; DestDir: "{app}"; \
    Check: (not IsPortableMode) and IsArm64; Flags: ignoreversion
; The licence texts of the bundled components. An installed copy keeps them beside the exe; a portable copy
; stays one file and gets them from the download page next to the exe instead.
Source: "..\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Check: not IsPortableMode; Flags: ignoreversion

[Icons]
; Portable mode skips the whole Tasks page (ShouldSkipPage), so neither task is ever selected there -
; the explicit Check here is belt-and-braces, and the Start Menu entry additionally needs its own guard
; since it carries no Task of its own.
Name: "{group}\{#AppName}"; Filename: "{code:GetAppExePath}"; Check: not IsPortableMode
Name: "{autodesktop}\{#AppName}"; Filename: "{code:GetAppExePath}"; Tasks: desktopicon; Check: not IsPortableMode

[Run]
; Autostart is written by the APP, not from here. Setup's own HKCU is the hive of whatever account
; approved the elevation prompt, which on a machine with a separate administrator account is not the
; person installing: their Run key would stay empty while a stranger's filled up. runasoriginaluser
; puts the app back in the installing user's context, where its own HKCU is the right one. It writes
; the value and exits; nothing is shown. Never in portable mode: a portable copy leaves nothing behind.
; Not on a self-update (/RELAUNCH=1) and not on any other silent upgrade (WasUpgrade): Inno reuses the
; previous install's task choices in a silent run, so every update switched autostart back on for a user
; who had turned it off inside the app. A first silent install still honours the task.
Filename: "{code:GetAppExePath}"; Parameters: "--set-autostart"; \
    Flags: runhidden waituntilterminated runasoriginaluser; \
    Tasks: autostart; Check: (not IsPortableMode) and (not WantsRelaunch) and (not KeepsAutostartSetting)
; Unticking the task in an interactive (re)install means "do not start with Windows": --clear-autostart
; removes an existing autostart value.
Filename: "{code:GetAppExePath}"; Parameters: "--clear-autostart"; \
    Flags: runhidden waituntilterminated runasoriginaluser; \
    Tasks: not autostart; Check: (not IsPortableMode) and (not WizardSilent)
; runasoriginaluser: without it a per-machine install would start the app with Setup's admin token,
; and the app is required to run unelevated.
Filename: "{code:GetAppExePath}"; Description: "{cm:LaunchAfter}"; \
    Flags: nowait postinstall skipifsilent runasoriginaluser
; The self-updater replaced a copy that was running and has to put it back. The Restart Manager
; offers to do that and does not do it reliably, so the app asks for it explicitly with /RELAUNCH=1.
; For an all-users install the app starts this Setup already elevated (Verb=runas), so Setup has no
; unelevated "original user" and runasoriginaluser would bring the app back as administrator, possibly
; as a different admin account with its own %APPDATA%. Starting it through explorer.exe hands the launch to
; the signed-in user's own, unelevated shell instead.
Filename: "{code:GetAppExePath}"; Flags: nowait runasoriginaluser; Check: WantsRelaunch and (not IsAdminInstallMode)
Filename: "{win}\explorer.exe"; Parameters: """{code:GetAppExePath}"""; Flags: nowait; \
    Check: WantsRelaunch and IsAdminInstallMode

[Registry]
; Creates nothing: the app writes the value itself (see [Run]). This entry exists only so uninstalling
; takes it away again. [UninstallRun] cannot do the same job: it has no runasoriginaluser flag, so it
; would look at the elevating account's hive rather than the user's. Uninstalling from the same account
; that installed (the ordinary case) therefore removes the value cleanly; an uninstall approved with a
; different administrator account may leave it, and the app's own autostart switch clears it.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; \
    ValueName: "UltimateUpdater"; Flags: uninsdeletevalue; Check: not IsPortableMode

[UninstallDelete]
; The marker file, and nothing else. A standard installation keeps its data in %APPDATA% (AppPaths
; decides that from the marker), so it never creates {app}\data at all, while an installation into a
; folder that already existed (D:\Tools, say) may well find someone else's "data" folder there.
; Removing that on uninstall would be silent data loss for a folder this installer never wrote.
Type: files; Name: "{app}\.installed"

[Code]
const
  { Where Inno records a standard installation of this AppId: it appends "_is1" to the AppId. Read
    to find out whether the app is already installed and, if so, where. Kept as a plain literal:
    nothing expands constants in it, so the braces are just characters. }
  UninstallKeyName =
    'Software\Microsoft\Windows\CurrentVersion\Uninstall\{8C4F2A91-3B7D-4E5A-9C21-6D8E4F1B2A73}_is1';
  AppPathValueName = 'Inno Setup: App Path';

var
  { The mode page, shown right after Welcome and before the directory page: everything downstream
    (default folder, whether Tasks/Icons/registry/marker happen, the installed file name, whether an
    uninstaller is built at all) reads the radio buttons rather than a Task, because a Task is only
    chosen AFTER the directory page in Inno's fixed page order, far too late to steer it. }
  ModePage: TWizardPage;
  InstallRadio, PortableRadio: TNewRadioButton;
  { Kept so the block can be re-centred once the page is actually shown: InitializeWizard runs before the
    wizard form has its final size, so SurfaceHeight is not yet the real one there. }
  ModeInstallInfo, ModePortableInfo: TNewStaticText;
  { Which mode the directory page was last prepared for: -1 = not yet, 0 = install, 1 = portable.
    Keeps Back/Next from overwriting a folder the user picked. }
  DirPageMode: Integer;
  { True while the wizard is being held above other windows so it cannot start hidden behind them. }
  HoldingFront: Boolean;
  { True once the wizard has really been the foreground window, so asking stops there and a page change
    never pulls it back in front of a window the user chose to switch to. }
  FrontReached: Boolean;
  { True when the standard installation of this scope was already there when Setup started, read once in
    InitializeSetup before anything is written. }
  WasUpgrade: Boolean;
  AutostartTaskSynced: Boolean;
  DeleteUserData: Boolean;

{ Windows refuses SetForegroundWindow to a process that is not already in front, which is exactly the
  position Setup is in when it is launched from a browser, Explorer or another app, so the call alone is
  not enough and the window has to be held on top until it really has the focus.

  Observed: fsStayOnTop + BringToFront + a bare SetForegroundWindow call, launched from an
  already-focused console window, exactly the scenario this comment describes, did NOT bring Setup's wizard to the front; the console stayed
  on top the entire run, confirmed by screenshot. Topmost alone is not enough either: a window can be
  WS_EX_TOPMOST and still lose the ACTIVE/focused slot to whatever else is already marked topmost or
  was more recently activated, which is what a plain-launched admin console can already be. }
function SetForegroundWindow(Wnd: HWND): BOOL;
  external 'SetForegroundWindow@user32.dll stdcall';

function AllowSetForegroundWindow(ProcessId: DWORD): BOOL;
  external 'AllowSetForegroundWindow@user32.dll stdcall';

function GetForegroundWindow: HWND;
  external 'GetForegroundWindow@user32.dll stdcall';

function GetWindowThreadProcessId(Wnd: HWND; ProcessId: Longint): DWORD;
  external 'GetWindowThreadProcessId@user32.dll stdcall';

function GetCurrentThreadId: DWORD;
  external 'GetCurrentThreadId@kernel32.dll stdcall';

function AttachThreadInput(AttachTo, AttachFrom: DWORD; Attach: BOOL): BOOL;
  external 'AttachThreadInput@user32.dll stdcall';

function SwitchToThisWindow(Wnd: HWND; AltTab: BOOL): Longint;
  external 'SwitchToThisWindow@user32.dll stdcall';

function SetWindowPos(Wnd: HWND; WndInsertAfter: Longint; X, Y, Cx, Cy: Integer; Flags: UINT): BOOL;
  external 'SetWindowPos@user32.dll stdcall';

const
  HWND_TOPMOST = -1;
  HWND_NOTOPMOST = -2;
  SWP_NOMOVE = $2;
  SWP_NOSIZE = $1;
  { ASFW_ANY: any process may take the foreground from this one. }
  ASFW_ANY = $FFFFFFFF;

{ The actual fix: SetForegroundWindow's own refusal is keyed to which THREAD last received user
  input, not which process. Temporarily attaching Setup's UI thread to the current foreground
  window's input state removes that restriction for the duration of the attachment: the standard
  Win32 workaround for exactly this refusal, stronger than relying on WS_EX_TOPMOST alone. Detaching
  again immediately after is required: leaving two threads attached would make them share input
  state (focus, key state, caret) for as long as both live, which is not something Setup should be
  doing to some other, unrelated foreground process for its whole run.

  On a test VM the AttachThreadInput trick above still lost
  on the very FIRST page (ModePage, no elevation involved yet): GetForegroundWindow still named
  something else right after SetForegroundWindow returned. SwitchToThisWindow does not go through
  the same foreground-lock check user32 applies to SetForegroundWindow, so it is tried as a second
  attempt only when the first one measurably failed; the TOPMOST/NOTOPMOST toggle then forces the
  window above whatever still holds the slot without leaving it pinned on top for the rest of the
  run (a plain TOPMOST flag alone is not enough by itself). }
procedure ForceForeground(Wnd: HWND);
var
  ForegroundWnd: HWND;
  ForegroundThread, OwnThread: DWORD;
  Attached: BOOL;
begin
  ForegroundWnd := GetForegroundWindow;
  OwnThread := GetCurrentThreadId;
  Attached := False;

  if (ForegroundWnd <> 0) and (ForegroundWnd <> Wnd) then
  begin
    ForegroundThread := GetWindowThreadProcessId(ForegroundWnd, 0);
    if (ForegroundThread <> 0) and (ForegroundThread <> OwnThread) then
      Attached := AttachThreadInput(OwnThread, ForegroundThread, True);
  end;

  SetForegroundWindow(Wnd);

  if Attached then
    AttachThreadInput(OwnThread, ForegroundThread, False);

  if GetForegroundWindow <> Wnd then
  begin
    SwitchToThisWindow(Wnd, True);
    SetWindowPos(Wnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE or SWP_NOSIZE);
    SetWindowPos(Wnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE or SWP_NOSIZE);
  end;
end;

function IsArm64: Boolean;
begin
  Result := ProcessorArchitecture = paArm64;
end;

{ True once the user has picked Portable on the mode page. False before the page has been seen at
  all, which is what a silent run needs: the self-updater shows no wizard, so nothing is selected
  there and it always behaves like a standard installation. }
function IsPortableMode: Boolean;
begin
  Result := (PortableRadio <> nil) and PortableRadio.Checked;
end;

{ The file name for whichever mode is currently chosen: one function so [Files], [Icons], [Run] and
  UninstallDisplayIcon all agree on what was actually written to the install folder. }
function GetExeName(Param: String): String;
begin
  if IsPortableMode then
    Result := '{#PortableExeName}'
  else
    Result := '{#AppExeName}';
end;

function GetAppExePath(Param: String): String;
begin
  Result := ExpandConstant('{app}\') + GetExeName('');
end;

{ The folder an existing standard installation lives in, or an empty string if there is none.

  Only the hive for the scope this run actually installs into is consulted. Reading HKLM first
  regardless of scope was wrong in both directions: a per-user run found the machine-wide
  installation and prefilled a Program Files folder it cannot write to, and with both scopes present
  it would have updated the other installation instead of its own. }
function ExistingInstallDir: String;
var
  Hive: Integer;
begin
  Result := '';
  if IsAdminInstallMode then
    Hive := HKLM
  else
    Hive := HKCU;

  if not RegQueryStringValue(Hive, UninstallKeyName, AppPathValueName, Result) then
    Result := '';
  if (Result <> '') and not DirExists(Result) then
    Result := '';
end;

{ Read once, before Setup writes anything: afterwards the uninstall key is there on a first install too. }
function InitializeSetup: Boolean;
begin
  { Runs un-elevated too, and lets the elevated copy Setup relaunches itself as take the foreground. }
  AllowSetForegroundWindow(ASFW_ANY);
  WasUpgrade := ExistingInstallDir <> '';
  Result := True;
end;

{ A silent upgrade keeps the app's own autostart setting: Inno would otherwise replay the old task choice
  and switch back on what the user turned off in the app. }
function KeepsAutostartSetting: Boolean;
begin
  Result := WizardSilent and WasUpgrade;
end;

{ An interactive reinstall would also replay the old task choice, so the box could come back ticked after the
  user turned autostart off in the app. The Tasks page therefore starts from what the Run key says now.
  Done once, so going Back and Next never undoes a change made on the page. Under another administrator
  account the key read is that account's, and the box is simply left for the user to set. }
procedure SyncAutostartTask;
begin
  if AutostartTaskSynced or (not WasUpgrade) then
    Exit;
  AutostartTaskSynced := True;
  if RegValueExists(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'UltimateUpdater') then
    WizardSelectTasks('autostart')
  else
    WizardSelectTasks('!autostart');
end;

function AddModeRadio(const Title: String; const ALeft, AWidth: Integer): TNewRadioButton;
begin
  Result := TNewRadioButton.Create(ModePage);
  Result.Parent := ModePage.Surface;
  Result.Caption := Title;
  Result.Font.Style := [fsBold];
  Result.Left := ALeft;
  Result.Width := AWidth;
  Result.Height := ScaleY(19);
end;

function AddModeInfo(const Description: String; const ALeft, AWidth: Integer): TNewStaticText;
begin
  Result := TNewStaticText.Create(ModePage);
  Result.Parent := ModePage.Surface;
  Result.Caption := Description;
  Result.WordWrap := True;
  Result.Left := ALeft;
  Result.Width := AWidth;
  Result.AdjustHeight;
end;

{ A hand-built page instead of CreateInputOptionPage: that one draws every option on a single line,
  which forced the short name and its explanation into one long sentence. Here each radio carries its
  own wrapped description underneath, and the whole block sits centred on the page both ways: a fixed
  content width, horizontally centred in the wizard surface (so the two choices no longer hug the left
  edge), with the descriptions aligned just under their radio's caption. }
{ Vertically centres the two choices in whatever height the page surface actually has. Called when the
  page is shown, not when it is built: at build time the wizard form has not been sized yet, so
  SurfaceHeight is still a placeholder and the block ended up above centre. }
procedure CenterModeBlock;
var
  TitleGap, BlockGap, BlockHeight, Available, Top: Integer;
begin
  if (InstallRadio = nil) or (ModeInstallInfo = nil) then
    Exit;

  TitleGap := ScaleY(4);
  BlockGap := ScaleY(22);

  { Re-measured HERE, not when the controls were built: AdjustHeight only knows a description's real
    wrapped height once the page is laid out in the font it actually renders in, and a description that
    wraps onto a second line was counted as one. That undercount is what left the block off centre however
    the arithmetic was written. }
  ModeInstallInfo.AdjustHeight;
  ModePortableInfo.AdjustHeight;

  BlockHeight := InstallRadio.Height + TitleGap + ModeInstallInfo.Height + BlockGap +
    PortableRadio.Height + TitleGap + ModePortableInfo.Height;

  { The surface is the whole area between the header and the buttons, so centring in it is what reads as
    centred in the window; the notebook height is the fallback if the surface reports nothing usable. }
  Available := ModePage.SurfaceHeight;
  if Available <= BlockHeight then
    Available := WizardForm.InnerNotebook.Height;

  Top := (Available - BlockHeight) div 2;
  if Top < 0 then
    Top := 0;

  InstallRadio.Top := Top;
  ModeInstallInfo.Top := InstallRadio.Top + InstallRadio.Height + TitleGap;
  PortableRadio.Top := ModeInstallInfo.Top + ModeInstallInfo.Height + BlockGap;
  ModePortableInfo.Top := PortableRadio.Top + PortableRadio.Height + TitleGap;
end;

procedure BringWizardToFront; forward;

procedure InitializeWizard;
var
  InstallInfo, PortableInfo: TNewStaticText;
  Indent, Surface, ContentWidth, BlockLeft, TitleGap, BlockGap, Top: Integer;
begin
  { Asked for here as well as on each page change: this is the earliest point the wizard form exists. }
  BringWizardToFront;

  ModePage := CreateCustomPage(wpWelcome,
    CustomMessage('ModeCaption'), CustomMessage('ModeDescription'));

  Surface := ModePage.SurfaceWidth;

  { Fixed, comfortable reading width, centred in the surface. Never wider than the surface itself. }
  ContentWidth := ScaleX(430);
  if ContentWidth > Surface then
    ContentWidth := Surface;
  BlockLeft := (Surface - ContentWidth) div 2;

  { No indent: the description starts flush under its title rather than stepped in from it. }
  Indent := 0;
  TitleGap := ScaleY(4);
  BlockGap := ScaleY(22);

  InstallRadio := AddModeRadio(CustomMessage('ModeInstallTitle'), BlockLeft, ContentWidth);
  InstallInfo := AddModeInfo(CustomMessage('ModeInstallInfo'), BlockLeft + Indent, ContentWidth - Indent);
  PortableRadio := AddModeRadio(CustomMessage('ModePortableTitle'), BlockLeft, ContentWidth);
  PortableInfo := AddModeInfo(CustomMessage('ModePortableInfo'), BlockLeft + Indent, ContentWidth - Indent);

  ModeInstallInfo := InstallInfo;
  ModePortableInfo := PortableInfo;

  { A first pass so the page is never laid out at all wrong; CurPageChanged centres it again with the
    surface's real height once the page is actually shown. }
  Top := (ModePage.SurfaceHeight - (InstallRadio.Height + TitleGap + InstallInfo.Height + BlockGap +
    PortableRadio.Height + TitleGap + PortableInfo.Height)) div 2;
  if Top < 0 then
    Top := 0;
  InstallRadio.Top := Top;
  InstallInfo.Top := InstallRadio.Top + InstallRadio.Height + TitleGap;
  PortableRadio.Top := InstallInfo.Top + InstallInfo.Height + BlockGap;
  PortableInfo.Top := PortableRadio.Top + PortableRadio.Height + TitleGap;

  InstallRadio.Checked := True;
  DirPageMode := -1;
end;

{ Dropped as soon as the wizard genuinely has the focus, so Setup is not left sitting above everything
  else for the rest of the run. }
procedure WizardActivated(Sender: TObject);
begin
  FrontReached := True;
  if HoldingFront then
  begin
    HoldingFront := False;
    WizardForm.FormStyle := fsNormal;
  end;
end;

{ Setup kept starting behind the window that launched it, which looks like nothing happened at all.

  Setting fsStayOnTop and dropping it again in the next statement cannot work:
  the two changes collapse into no change before the window manager ever sees a top-most window, and
  BringToFront on its own is subject to Windows' foreground lock, which denies the foreground to a process
  that is not already in it. So the wizard is held on top and only released once it has actually been
  activated. }
procedure BringWizardToFront;
begin
  if FrontReached then
    Exit;

  if GetForegroundWindow = WizardForm.Handle then
  begin
    WizardActivated(nil);
    Exit;
  end;

  { The handler goes on BEFORE the activation attempt: if the window comes to the front immediately,
    OnActivate fires during ForceForeground, and hooking it afterwards would miss that and leave
    Setup top-most for the rest of the run. }
  WizardForm.OnActivate := @WizardActivated;
  if not HoldingFront then
  begin
    HoldingFront := True;
    WizardForm.FormStyle := fsStayOnTop;
  end;
  WizardForm.BringToFront;
  ForceForeground(WizardForm.Handle);
  if GetForegroundWindow = WizardForm.Handle then
    WizardActivated(nil);
end;

{ Portable mode skips the whole Tasks page: neither task (desktop icon, autostart) means anything for
  a copy that is meant to leave nothing behind on the machine. }
function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (PageID = wpSelectTasks) and IsPortableMode;
end;

{ The directory page is shared by both modes (there is still always a folder to put the exe in), but
  what it says and suggests differs. Portable suggests the folder Setup itself was started from, so
  the file lands next to the download or on the stick it was run from; a standard installation
  suggests the folder an existing installation already uses, and Program Files only when there is
  none. Rewritten only when the mode changed, so going Back and Next again never throws away a folder
  the user browsed to or typed. }
{ A Setup message as caption text. The wizard's own pages expand the [name] and [name/ver] placeholders of a
  message themselves; a caption set from SetupMessage in code does not, and would show them as typed. }
function ExpandedSetupMessage(const Id: TSetupMessageID): String;
begin
  Result := SetupMessage(Id);
  StringChangeEx(Result, '[name/ver]', '{#AppName} {#AppVersion}', True);
  StringChangeEx(Result, '[name]', '{#AppName}', True);
end;

procedure CurPageChanged(CurPageID: Integer);
var
  Mode: Integer;
  Existing: String;
begin
  { The first page that actually appears is where Setup can first be seen, and where it was being
    left behind whatever window started it, so it asks for the foreground here.

    NOT keyed to wpWelcome, because Inno's default
    is DisableWelcomePage=yes, this script does not turn it back on, so wpWelcome never becomes the
    current page and the call would sit behind a condition that could not be true.
    BringWizardToFront stops for good once the wizard really is the foreground window; until then every
    page change tries again. }
  BringWizardToFront;

  if CurPageID = wpSelectTasks then
    SyncAutostartTask;

  { The mode page: centre the two choices now that the surface has its real height, and pull the header's
    description text out to the same left edge as the page title, instead of the indent Inno gives it. }
  if (ModePage <> nil) and (CurPageID = ModePage.ID) then
  begin
    CenterModeBlock;
    WizardForm.PageDescriptionLabel.Left := WizardForm.PageNameLabel.Left;
    WizardForm.PageDescriptionLabel.Width := WizardForm.PageNameLabel.Width;
    Exit;
  end;

  if CurPageID <> wpSelectDir then
    Exit;

  Mode := 0;
  if IsPortableMode then
    Mode := 1;
  if Mode = DirPageMode then
    Exit;
  DirPageMode := Mode;

  if IsPortableMode then
  begin
    WizardForm.SelectDirLabel.Caption := CustomMessage('PortableDirDescription');
    { Next to Setup itself, in a folder of its own rather than loose in the download folder
      so a portable copy never scatters its data file beside unrelated downloads. }
    WizardForm.DirEdit.Text := AddBackslash(ExpandConstant('{src}')) + '{#AppName}';
  end
  else
  begin
    Existing := ExistingInstallDir;
    if Existing <> '' then
    begin
      WizardForm.SelectDirLabel.Caption := CustomMessage('UpdateDirDescription');
      WizardForm.DirEdit.Text := Existing;
    end
    else
    begin
      WizardForm.SelectDirLabel.Caption := ExpandedSetupMessage(msgSelectDirDesc);
      WizardForm.DirEdit.Text := ExpandConstant('{autopf}\{#AppName}');
    end;
  end;
end;

{ Quotes a value for a PowerShell single-quoted string. }
function PsQuote(const Value: String): String;
begin
  { A single quote inside a PowerShell single-quoted string is written twice. A folder name may
    legitimately contain one, and without this the rest of the command would be read as code.
    PowerShell also takes the typographic single quotes for one (an apostrophe in a user name is
    often U+2019), so those are written twice as well. }
  Result := Value;
  StringChangeEx(Result, '''', '''''', True);
  StringChangeEx(Result, #$2018, #$2018#$2018, True);
  StringChangeEx(Result, #$2019, #$2019#$2019, True);
  StringChangeEx(Result, #$201A, #$201A#$201A, True);
  StringChangeEx(Result, #$201B, #$201B#$201B, True);
end;

{ The app holds a named mutex exactly while it installs updates or cleans up (BusySignal in the app). The
  name carries the SID of the user who runs the app, which is not necessarily the account Setup runs
  under (a separate administrator approves the prompt), so the SID is taken from the owner of the running
  process instead of from Setup. The mutex lives in the session of the app, and Local\ is the session of
  the process that opens it: a copy in Setup's own session is probed as Local\, a copy in another session
  (an elevated per-machine Setup started by a different account) as Session\<id>\, so it is not mistaken
  for idle. Exit code 10 means: a copy in this folder is busy. Only a clean exit 0
  means idle: a mutex that exists but cannot be opened, an owner that cannot be looked up, a PowerShell
  that does not start or any other exit code all count as busy, because the probe is what stands between
  a silent Setup and an install that is cut off.

  A copy started as administrator is invisible to this unelevated process: Windows hides its path, and it
  can neither be signalled by window message nor stopped. Whether one runs from the install folder is
  therefore read from the exe itself: a running exe cannot be opened for writing (sharing violation), which
  needs no rights on the process. Such a hidden copy is probed for busy like any other, and is asked to end
  through a named event the app creates for exactly this (ExitRequestListener), which refuses while work is
  running. }
const
  BusyExitCode = 10;
  StillRunningExitCode = 20;

function PowerShellPath: String;
begin
  Result := ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe');
end;

function SetEnvironmentVariable(Name: String; Value: String): Boolean;
  external 'SetEnvironmentVariableW@kernel32.dll stdcall';
function ClearEnvironmentVariable(Name: String; Value: Cardinal): Boolean;
  external 'SetEnvironmentVariableW@kernel32.dll stdcall';

function IsCodeLoadingVariable(const Name: String): Boolean;
var
  Upper: String;
begin
  Upper := Uppercase(Name);
  Result := (Pos('COR_', Upper) = 1) or (Pos('CORECLR_', Upper) = 1) or
    (Pos('COMPLUS_', Upper) = 1) or (Pos('DOTNET_', Upper) = 1);
end;

procedure ClearCodeLoadingVariablesFrom(const Key: String);
var
  Names: TArrayOfString;
  I: Integer;
begin
  if RegGetValueNames(HKEY_CURRENT_USER, Key, Names) then
    for I := 0 to GetArrayLength(Names) - 1 do
      if IsCodeLoadingVariable(Names[I]) then
        ClearEnvironmentVariable(Names[I], 0);
end;

{ The per-session subkeys below the key (HKCU\Volatile Environment\<SessionId>): Windows loads their values into
  a new process's environment as well, and the user can write them like the key itself. }
procedure ClearCodeLoadingVariablesFromSubkeys(const Key: String);
var
  Subkeys: TArrayOfString;
  I: Integer;
begin
  if RegGetSubkeyNames(HKEY_CURRENT_USER, Key, Subkeys) then
    for I := 0 to GetArrayLength(Subkeys) - 1 do
      ClearCodeLoadingVariablesFrom(Key + '\' + Subkeys[I]);
end;

{ PowerShell runs elevated here but starts with the user's environment, which any program of that user can
  change: a command planted in a PATH folder wins over the Windows cmdlets, a module in the Documents folder
  shadows CimCmdlets, and the .NET profiler variables load a DLL before the script starts. Setup's own
  environment is therefore reduced to Windows folders before every PowerShell call, and the script pins its
  module path once more. }
procedure PrepareElevatedPowerShell;
var
  Sys: String;
begin
  Sys := ExpandConstant('{sys}');
  SetEnvironmentVariable('Path', Sys + ';' + Sys + '\Wbem;' + Sys + '\WindowsPowerShell\v1.0');
  SetEnvironmentVariable('PSModulePath', Sys + '\WindowsPowerShell\v1.0\Modules');
  { Also user-writable through HKCU\Environment: a changed windir or SystemRoot is a known way to steer
    elevated Windows code to a folder of the user's choosing. }
  SetEnvironmentVariable('SystemRoot', ExpandConstant('{win}'));
  SetEnvironmentVariable('windir', ExpandConstant('{win}'));
  SetEnvironmentVariable('ComSpec', Sys + '\cmd.exe');
  SetEnvironmentVariable('PATHEXT', '.COM;.EXE;.BAT;.CMD;.VBS;.VBE;.JS;.JSE;.WSF;.WSH;.MSC');
  ClearCodeLoadingVariablesFrom('Environment');
  ClearCodeLoadingVariablesFrom('Volatile Environment');
  ClearCodeLoadingVariablesFromSubkeys('Volatile Environment');
  ClearEnvironmentVariable('COR_ENABLE_PROFILING', 0);
  ClearEnvironmentVariable('COR_PROFILER', 0);
  ClearEnvironmentVariable('COR_PROFILER_PATH', 0);
  ClearEnvironmentVariable('COR_PROFILER_PATH_32', 0);
  ClearEnvironmentVariable('COR_PROFILER_PATH_64', 0);
  ClearEnvironmentVariable('COMPlus_InstallRoot', 0);
  ClearEnvironmentVariable('COMPlus_Version', 0);
end;

function PowerShellArgs(const Script: String): String;
begin
  PrepareElevatedPowerShell;
  Result := '-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command "' +
    '$env:PSModulePath = $PSHOME + ''\Modules''; ' + Script + '"';
end;

{ The copies that would hold Setup's files: by PATH, so a portable copy running from somewhere else
  is never touched (same reasoning as InitializeUninstall). $hidden are the processes named like the app
  whose path this process may not read (an elevated copy); Running is true while an exe of the install
  folder is in use, which is what makes a hidden one count as ours. $watch is what the busy probe checks. }
function RunningCopiesScript: String;
begin
  Result :=
    '$p = @(''' + PsQuote(ExpandConstant('{app}\{#AppExeName}')) + ''', ''' +
    PsQuote(ExpandConstant('{app}\{#PortableExeName}')) + '''); ' +
    '$copies = @(Get-Process -ErrorAction SilentlyContinue | ' +
    'Where-Object { $_.Path -and ($p -contains $_.Path) }); ' +
    'function Hidden { @(Get-Process -Name ''' + PsQuote(ChangeFileExt('{#AppExeName}', '')) + ''' -ErrorAction SilentlyContinue | ' +
    'Where-Object { -not $_.Path }) }; $hidden = Hidden; ' +
    'function Running { foreach ($f in $p) { if (Test-Path -LiteralPath $f) { ' +
    'try { $fs = [System.IO.File]::Open($f, ''Open'', ''Write'', ''ReadWrite''); $fs.Dispose() } ' +
    'catch [System.IO.IOException] { if (($_.Exception.HResult -band 0xFFFF) -eq 32) { return $true } } ' +
    'catch { if ((Hidden).Count -gt 0) { return $true } } } }; return $false }; ' +
    '$watch = @($copies); if ($hidden.Count -gt 0 -and (Running)) { $watch += $hidden }; ';
end;

function InstallingCopyRuns: Boolean;
var
  Started: Boolean;
  ResultCode: Integer;
  Script: String;
begin
  Script :=
    RunningCopiesScript +
    '$busy = $false; ' +
    '$s = [System.Diagnostics.Process]::GetCurrentProcess().SessionId; ' +
    '$me = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value; ' +
    'foreach ($c in $watch) { ' +
    '$o = Get-CimInstance Win32_Process -Filter (''ProcessId='' + $c.Id) -ErrorAction SilentlyContinue | ' +
    'Invoke-CimMethod -MethodName GetOwnerSid -ErrorAction SilentlyContinue; ' +
    { A hidden copy's owner is often unreadable too; it is then taken to be the person running Setup. The
      app guards itself anyway by refusing the exit request while it works. }
    '$sid = if ($o -and $o.Sid) { $o.Sid } elseif (-not $c.Path) { $me } else { $null }; ' +
    'if (-not $sid) { $busy = $true; continue }; ' +
    '$m = $null; ' +
    '$n = if ($c.SessionId -eq $s) { ''Local\UltimateUpdater-Busy-'' + $sid } ' +
    'else { ''Session\'' + $c.SessionId + ''\UltimateUpdater-Busy-'' + $sid }; ' +
    { The mutex grants the user Synchronize only, which is all this open asks for. }
    'try { if ([System.Threading.Mutex]::TryOpenExisting($n, [System.Security.AccessControl.MutexRights]::Synchronize, [ref]$m)) ' +
    '{ $m.Dispose(); $busy = $true } } catch { $busy = $true } }; ' +
    'if ($busy) { exit ' + IntToStr(BusyExitCode) + ' } else { exit 0 }';
  Started := Exec(PowerShellPath,
       PowerShellArgs(Script), '',
       SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := (not Started) or (ResultCode <> 0);
end;

{ True when Setup was started with the given bare switch. The param constant only reads /Name=value, and the
  self-updater's switch carries no value. }
function HasSwitch(const Name: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), Name) = 0 then
    begin
      Result := True;
      Exit;
    end;
end;

{ Needed for the exe write lock without PowerShell (see StopRunningCopies). }
const
  GENERIC_WRITE = $40000000;
  FILE_SHARE_READ_WRITE = 3;
  OPEN_EXISTING = 3;

function CreateFileW(FileName: String; DesiredAccess, ShareMode: Cardinal; Security: Integer;
  Disposition, Flags: Cardinal; Template: Integer): Integer;
  external 'CreateFileW@kernel32.dll stdcall';

function CloseHandle(Handle: Integer): Integer;
  external 'CloseHandle@kernel32.dll stdcall';

{ True while an exe of the install folder cannot be opened for writing: a running exe is locked, and that
  needs no rights on the process, so it also sees an elevated copy. Opened with OPEN_EXISTING, so nothing is
  created or cut off, and shared for reading and writing like the script's own probe. Any open failure of an
  exe that exists counts as in use, because the question is only whether Setup may go on. }
function InstallFolderExeInUse: Boolean;
var
  Names: array[0..1] of String;
  I, Handle: Integer;
begin
  Result := False;
  Names[0] := ExpandConstant('{app}\{#AppExeName}');
  Names[1] := ExpandConstant('{app}\{#PortableExeName}');
  for I := 0 to 1 do
    if FileExists(Names[I]) then
    begin
      Handle := CreateFileW(Names[I], GENERIC_WRITE, FILE_SHARE_READ_WRITE, 0, OPEN_EXISTING,
        FILE_ATTRIBUTE_NORMAL, 0);
      if Handle = -1 then
        Result := True
      else
        CloseHandle(Handle);
    end;
end;

var
  { Set by the caller before StopRunningCopies: look at the busy mutex once more right before the copies are
    ended. Left False when the caller already asked about a busy app and was told to go on (the user said yes,
    or a silent uninstall, which closes it by design) or when the app's own updater started this Setup. }
  StopRecheckBusy: Boolean;
  { Set by StopRunningCopies: a copy turned out to be busy at that last look, so it was left running. }
  StopFoundBusy: Boolean;

{ The part of the close script that looks at the busy mutex of every copy it is about to end (the same name and
  the same Synchronize-only open as InstallingCopyRuns). The first check of Setup runs in a PowerShell of its
  own, one to two seconds before this one, and a run can start in that gap; ending the app then would cut it off
  without a word, although the app itself refuses a graceful close while it works. Exit code 10: busy. A copy
  whose owner cannot be read counts as busy. }
function StopBusyRecheckScript: String;
begin
  Result := '';
  if not StopRecheckBusy then
    Exit;
  Result :=
    '$busy = $false; ' +
    'foreach ($c in $copies) { ' +
    '$o = Get-CimInstance Win32_Process -Filter (''ProcessId='' + $c.Id) -ErrorAction SilentlyContinue | ' +
    'Invoke-CimMethod -MethodName GetOwnerSid -ErrorAction SilentlyContinue; ' +
    'if (-not ($o -and $o.Sid)) { $busy = $true; continue }; ' +
    '$m = $null; ' +
    '$n = if ($c.SessionId -eq $s) { ''Local\UltimateUpdater-Busy-'' + $o.Sid } ' +
    'else { ''Session\'' + $c.SessionId + ''\UltimateUpdater-Busy-'' + $o.Sid }; ' +
    'try { if ([System.Threading.Mutex]::TryOpenExisting($n, [System.Security.AccessControl.MutexRights]::Synchronize, [ref]$m)) ' +
    '{ $m.Dispose(); $busy = $true } } catch { $busy = $true } }; ' +
    'if ($busy) { exit ' + IntToStr(BusyExitCode) + ' }; ';
end;

{ Ends the copies in the install folder and waits for them to be gone. A tray-resident copy answers the
  Restart Manager's close request with "ok" and stays alive, so it is ended here, before the Restart
  Manager looks, to keep the "applications in use" page from appearing.
  A copy whose path cannot be read (started as administrator) is asked to end through its exit event, named
  after the user and a hash of the install folder (ExitRequestListener builds the same name), so a copy in
  another folder or of another user is not reached; the event is opened for modify access only. After at most
  10 seconds and three more checks a second apart, any exe of the folder still in use means Setup cannot go on: False. }
function StopRunningCopies: Boolean;
var
  I: Integer;
  Started: Boolean;
  ResultCode: Integer;
  Script: String;
begin
  StopFoundBusy := False;
  Script :=
    RunningCopiesScript +
    '$s = [System.Diagnostics.Process]::GetCurrentProcess().SessionId; ' +
    '$me = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value; ' +
    '$x = [System.Security.Cryptography.SHA256]::Create().ComputeHash([System.Text.Encoding]::UTF8.GetBytes(' +
    '(''' + PsQuote(ExpandConstant('{app}')) + ''').TrimEnd([char[]]''\/'').ToLowerInvariant())); ' +
    '$hash = [System.BitConverter]::ToString($x, 0, 8).Replace(''-'', '''').ToLowerInvariant(); ' +
    { Before the exit event goes to any hidden copy: a busy verdict leaves every copy running. }
    StopBusyRecheckScript +
    'if ($hidden.Count -gt 0 -and (Running)) { foreach ($h in $hidden) { ' +
    '$sids = @($me); ' +
    '$o = Get-CimInstance Win32_Process -Filter (''ProcessId='' + $h.Id) -ErrorAction SilentlyContinue | ' +
    'Invoke-CimMethod -MethodName GetOwnerSid -ErrorAction SilentlyContinue; ' +
    'if ($o -and $o.Sid) { $sids += $o.Sid }; ' +
    'foreach ($sid in ($sids | Select-Object -Unique)) { ' +
    '$n = if ($h.SessionId -eq $s) { ''Local\UltimateUpdater-Exit-'' + $sid + ''-'' + $hash } ' +
    'else { ''Session\'' + $h.SessionId + ''\UltimateUpdater-Exit-'' + $sid + ''-'' + $hash }; ' +
    '$e = $null; ' +
    'try { if ([System.Threading.EventWaitHandle]::TryOpenExisting($n, [System.Security.AccessControl.EventWaitHandleRights]::Modify, [ref]$e)) ' +
    '{ [void]$e.Set(); $e.Dispose() } } catch { } } } }; ' +
    '$copies | Stop-Process -Force -ErrorAction SilentlyContinue; ' +
    '$copies | Wait-Process -Timeout 5 -ErrorAction SilentlyContinue; ' +
    '$w = [System.Diagnostics.Stopwatch]::StartNew(); ' +
    'while ((Running) -and $w.Elapsed.TotalSeconds -lt 10) { Start-Sleep -Milliseconds 250 }; ' +
    { A write lock from an antivirus scan or a backup looks like a running copy; it has to hold a few
      more checks, a second apart, to count. }
    'for ($i = 0; $i -lt 3 -and (Running); $i++) { Start-Sleep -Seconds 1 }; ' +
    'if (Running) { exit ' + IntToStr(StillRunningExitCode) + ' } else { exit 0 }';
  Started := Exec(PowerShellPath,
       PowerShellArgs(Script), '',
       SW_HIDE, ewWaitUntilTerminated, ResultCode);
  { Only the script's own verdict (closed, or still running) is taken at its word. A PowerShell that did not
    start or failed some other way proves nothing about the copies, and calling that "closed" let a silent
    uninstall hang on an elevated copy: fail closed, with the same still-running question asked directly. }
  if Started and (ResultCode = BusyExitCode) then
  begin
    StopFoundBusy := True;
    Result := False;
  end
  else if Started and ((ResultCode = 0) or (ResultCode = StillRunningExitCode)) then
    Result := ResultCode <> StillRunningExitCode
  else
  begin
    Log('The close script gave no verdict (started: ' + IntToStr(Ord(Started)) + ', exit code: ' +
      IntToStr(ResultCode) + '); checking the exe lock instead.');
    Result := True;
    for I := 1 to 3 do
    begin
      if I > 1 then
        Sleep(1000);
      Result := not InstallFolderExeInUse;
      if Result then
        Break;
    end;
  end;
end;

{ Attributes of a path (0xFFFFFFFF when it does not exist); used to refuse links before a folder is removed. }
function GetPurgeAttributes(const Path: String): DWORD;
  external 'GetFileAttributesW@kernel32.dll stdcall';

const
  { The optional background service of a per-machine install. Setup never creates it (the app does, through its
    elevated worker, when it is first needed); Setup only stops it while files are replaced and removes it with
    the app. The name is fixed: nothing else is ever acted on. }
  OwnServiceName = 'UltimateUpdaterService';
  ErrorServiceCannotAcceptControl = 1061;
  ErrorServiceNotActive = 1062;

var
  { True when the service ran when Setup stopped it, so it is started again after the files are in place. }
  ServiceWasRunning: Boolean;

{ The service belongs to a per-machine install only: a per-user install and a portable copy never get one. }
function ServiceInScope: Boolean;
begin
  Result := IsAdminInstallMode and (not IsPortableMode);
end;

{ One call of sc.exe on the own service. The full System32 path, never a name looked up on %PATH%, because Setup
  runs elevated here; the environment is reduced to Windows folders first like for PowerShell; no window; waited for. }
function RunSc(const Verb: String; var ResultCode: Integer): Boolean;
begin
  PrepareElevatedPowerShell;
  Result := Exec(ExpandConstant('{sys}\sc.exe'), Verb + ' ' + OwnServiceName, '', SW_HIDE,
    ewWaitUntilTerminated, ResultCode);
  if not Result then
    Log('sc.exe ' + Verb + ' could not be started.');
end;

function OwnServiceExists: Boolean;
var
  Code: Integer;
begin
  Result := RunSc('query', Code) and (Code = 0);
end;

{ Stops the service and waits until it is gone, so the exe it holds open can be replaced. True when it was running.
  A stop that does not finish is only logged: Setup goes on and reports a locked file the usual way. }
function StopOwnService: Boolean;
var
  Code, I: Integer;
begin
  Result := False;
  if not RunSc('stop', Code) then Exit;
  if Code = ErrorServiceNotActive then Exit;
  if (Code <> 0) and (Code <> ErrorServiceCannotAcceptControl) then
  begin
    Log('The service did not accept the stop request (code ' + IntToStr(Code) + ').');
    Exit;
  end;
  Result := True;
  { A repeated stop answers "not active" once the service has ended. }
  for I := 1 to 40 do
  begin
    Sleep(500);
    if RunSc('stop', Code) and (Code = ErrorServiceNotActive) then Exit;
  end;
  Log('The service was still stopping after 20 seconds.');
end;

procedure StartOwnServiceAgain;
var
  Code: Integer;
begin
  if ServiceWasRunning then
  begin
    ServiceWasRunning := False;
    if (not RunSc('start', Code)) or (Code <> 0) then
      Log('The service was not started again (code ' + IntToStr(Code) + ').');
  end;
end;

{ Before files are replaced or deleted: the running service holds the exe open and would count as a running copy. }
procedure StopOwnServiceForFiles;
begin
  ServiceWasRunning := False;
  if ServiceInScope and OwnServiceExists then
    ServiceWasRunning := StopOwnService;
end;

procedure DeleteOwnService;
var
  Code: Integer;
begin
  if OwnServiceExists then
  begin
    StopOwnService;
    if (not RunSc('delete', Code)) or (Code <> 0) then
      Log('The service could not be deleted (code ' + IntToStr(Code) + ').');
  end;
end;

const
  FILE_READ_ATTRIBUTES = $80;
  READ_CONTROL = $20000;
  FILE_SHARE_ALL = 7;
  FILE_FLAG_BACKUP_SEMANTICS = $02000000;
  FILE_FLAG_OPEN_REPARSE_POINT = $00200000;
  SE_FILE_OBJECT = 1;
  OWNER_SECURITY_INFORMATION = 1;
  WinLocalSystemSid = 22;
  WinBuiltinAdministratorsSid = 26;
  FinalPathBufferSize = 1024;

function GetFinalPathNameByHandleW(Handle: Integer; Path: String; PathLength, Flags: Cardinal): Cardinal;
  external 'GetFinalPathNameByHandleW@kernel32.dll stdcall';

function GetSecurityInfo(Handle: Integer; ObjectType, SecurityInfo: Cardinal; var Owner: Cardinal;
  Group, Dacl, Sacl: Cardinal; var Descriptor: Cardinal): Cardinal;
  external 'GetSecurityInfo@advapi32.dll stdcall';

function IsWellKnownSid(Sid, WellKnownSidType: Cardinal): Integer;
  external 'IsWellKnownSid@advapi32.dll stdcall';

function LocalFree(Memory: Cardinal): Cardinal;
  external 'LocalFree@kernel32.dll stdcall';

const
  DACL_SECURITY_INFORMATION = 4;
  ACL_SIZE_INFORMATION = 2;
  { Everything that lets an account change what a folder holds or who may: add a file (2), add a subfolder (4),
    delete a child (40), delete (10000), change the permissions (40000), take the owner (80000) and the raw generic
    bits GenericAll (10000000) and GenericWrite (40000000), which stand unexpanded in a stored entry for all of it. }
  ChangingRights = $500D0046;
  ACE_ALLOWED = 0;
  ACE_ALLOWED_COMPOUND = 4;
  ACE_ALLOWED_OBJECT = 5;
  ACE_ALLOWED_CALLBACK = 9;
  ACE_ALLOWED_CALLBACK_OBJECT = 11;

type
  { The first eight bytes of every allow entry: type, flags, size, access mask. The account's SID follows. }
  TAceHead = record
    AceType: Byte;
    AceFlags: Byte;
    AceSize: Word;
    Mask: Cardinal;
  end;

  TAclSizeInformation = record
    AceCount: Integer;
    AclBytesInUse: Cardinal;
    AclBytesFree: Cardinal;
  end;

function GetSecurityInfoDacl(Handle: Integer; ObjectType, SecurityInfo: Cardinal; Owner, Group: Cardinal;
  var Dacl: Cardinal; Sacl: Cardinal; var Descriptor: Cardinal): Cardinal;
  external 'GetSecurityInfo@advapi32.dll stdcall';

function GetAclInformation(Acl: Cardinal; var Info: TAclSizeInformation; InfoLength, InfoClass: Cardinal): Integer;
  external 'GetAclInformation@advapi32.dll stdcall';

function GetAce(Acl: Cardinal; AceIndex: Integer; var Ace: Cardinal): Integer;
  external 'GetAce@advapi32.dll stdcall';

function ConvertStringSidToSidW(StringSid: String; var Sid: Cardinal): Integer;
  external 'ConvertStringSidToSidW@advapi32.dll stdcall';

function EqualSid(Sid1, Sid2: Cardinal): Integer;
  external 'EqualSid@advapi32.dll stdcall';

procedure ReadAceHead(var Head: TAceHead; Source, Count: Cardinal);
  external 'RtlMoveMemory@kernel32.dll stdcall';

{ True when the SID is the one the text names (an unreadable text or SID never matches). }
function SidIsText(Sid: Cardinal; const Text: String): Boolean;
var
  Known: Cardinal;
begin
  Result := False;
  Known := 0;
  if ConvertStringSidToSidW(Text, Known) = 0 then Exit;
  try
    Result := EqualSid(Sid, Known) <> 0;
  finally
    LocalFree(Known);
  end;
end;

{ Administrators, SYSTEM, TrustedInstaller and CREATOR OWNER (an entry for the creator counts as the owner, which
  is checked on its own): the same four accounts the app trusts on a folder it keeps (AdminOnlyDirectory). }
function SidIsTrustedPrincipal(Sid: Cardinal): Boolean;
begin
  Result := SidIsText(Sid, 'S-1-5-32-544') or SidIsText(Sid, 'S-1-5-18') or
    SidIsText(Sid, 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464') or
    SidIsText(Sid, 'S-1-3-0');
end;

{ True only when no allow entry of the folder's DACL gives any account but the four above a right that changes what
  the folder holds or who may (ChangingRights). Inherit-only entries count too: they are the rights of every child
  made later. Deny entries are not subtracted, so a mixed list errs towards refusing; a folder without a DACL (open
  to everyone), an unreadable entry and an entry type whose account cannot be told count as not trusted. The same
  rule the app applies through AdminOnlyDirectory.OnlyTrustedCanChange. }
function DaclIsAdminOnly(Handle: Integer): Boolean;
var
  Dacl, Descriptor, Ace: Cardinal;
  Info: TAclSizeInformation;
  Head: TAceHead;
  I: Integer;
begin
  Result := False;
  Dacl := 0;
  Descriptor := 0;
  if GetSecurityInfoDacl(Handle, SE_FILE_OBJECT, DACL_SECURITY_INFORMATION, 0, 0, Dacl, 0, Descriptor) <> 0 then Exit;
  try
    if Dacl = 0 then Exit;
    Info.AceCount := 0;
    if GetAclInformation(Dacl, Info, 12, ACL_SIZE_INFORMATION) = 0 then Exit;
    Result := True;
    for I := 0 to Info.AceCount - 1 do
    begin
      Ace := 0;
      if (GetAce(Dacl, I, Ace) = 0) or (Ace = 0) then
      begin
        Result := False;
        Break;
      end;
      ReadAceHead(Head, Ace, 8);
      if (Head.Mask and ChangingRights) = 0 then
        Continue;
      if (Head.AceType = ACE_ALLOWED) or (Head.AceType = ACE_ALLOWED_CALLBACK) then
      begin
        { The SID starts right after the mask. }
        if not SidIsTrustedPrincipal(Ace + 8) then
        begin
          Result := False;
          Break;
        end;
      end
      else if (Head.AceType = ACE_ALLOWED_COMPOUND) or (Head.AceType = ACE_ALLOWED_OBJECT) or
              (Head.AceType = ACE_ALLOWED_CALLBACK_OBJECT) then
      begin
        { Their SID sits behind variable parts this script does not parse: never trusted. }
        Result := False;
        Break;
      end;
    end;
  finally
    LocalFree(Descriptor);
  end;
end;

{ The folder as the object manager really reached it: opened without following a link in its last component and
  with backup semantics (a directory), then named by the handle (\\?\C:\...). A junction or symlink in any parent
  level, also the object-manager symlink that is no NTFS reparse point, shows up as a different final path. With
  RequireAdminOwner the owner must be Administrators or SYSTEM (ProgramData hands every user CREATOR OWNER rights
  on a folder he creates, so a user-made level is owned by that user) AND the DACL must give no other account a
  right to change the folder (DaclIsAdminOnly), both read from the one handle the final path comes from. '' when the
  folder cannot be opened, the owner or the DACL is not trusted or the name cannot be read: every caller treats
  that as "do not touch". }
function FolderFinalPath(const Path: String; RequireAdminOwner: Boolean): String;
var
  Handle, Len: Integer;
  Buffer: String;
  Owner, Descriptor: Cardinal;
begin
  Result := '';
  Handle := CreateFileW(Path, FILE_READ_ATTRIBUTES or READ_CONTROL, FILE_SHARE_ALL, 0, OPEN_EXISTING,
    FILE_FLAG_BACKUP_SEMANTICS or FILE_FLAG_OPEN_REPARSE_POINT, 0);
  if Handle = -1 then Exit;
  try
    if RequireAdminOwner then
    begin
      Owner := 0;
      Descriptor := 0;
      if GetSecurityInfo(Handle, SE_FILE_OBJECT, OWNER_SECURITY_INFORMATION, Owner, 0, 0, 0, Descriptor) <> 0 then
        Exit;
      try
        if (Owner = 0) or ((IsWellKnownSid(Owner, WinBuiltinAdministratorsSid) = 0) and
           (IsWellKnownSid(Owner, WinLocalSystemSid) = 0)) then
          Exit;
      finally
        LocalFree(Descriptor);
      end;
      if not DaclIsAdminOnly(Handle) then
        Exit;
    end;
    SetLength(Buffer, FinalPathBufferSize);
    Len := GetFinalPathNameByHandleW(Handle, Buffer, FinalPathBufferSize, 0);
    if (Len > 0) and (Len < FinalPathBufferSize) then
      Result := Copy(Buffer, 1, Len);
  finally
    CloseHandle(Handle);
  end;
end;

{ True for a real directory that is no link in its last component. }
function IsPlainFolder(const Path: String): Boolean;
var
  Attributes: DWORD;
begin
  Attributes := GetPurgeAttributes(Path);
  Result := (Attributes <> $FFFFFFFF) and ((Attributes and $10) <> 0) and ((Attributes and $400) = 0);
end;

{ One level of the service's folder tree: a plain directory, owned by Administrators or SYSTEM, whose DACL lets no
  other account change it, and whose final path is exactly Expected (the final path of the level above plus the
  level's name). }
function FolderLevelIsTrusted(const Path, Expected: String): Boolean;
begin
  Result := IsPlainFolder(Path) and (CompareText(FolderFinalPath(Path, True), Expected) = 0);
end;

{ Only the service's own folder (its protected config, state and logs). Nothing else below the app's ProgramData
  root goes: the machine quarantine and the driver backups stay. Setup runs elevated and ProgramData lets any user
  create a folder there, so BOTH levels (%ProgramData%\UltimateUpdater and its service folder) must pass
  FolderLevelIsTrusted before anything is deleted: a junction, a symlink or a user-owned level anywhere on the way
  is left alone and logged, like the same rule the app keeps through AdminOnlyDirectory. }
procedure RemoveServiceFolder;
var
  Base, Root, Folder, FinalBase: String;
begin
  Base := ExpandConstant('{commonappdata}');
  Root := Base + '\UltimateUpdater';
  Folder := Root + '\service';
  { Nothing there (the service was never set up): nothing to do and nothing to log. }
  if (GetPurgeAttributes(Root) = $FFFFFFFF) or (GetPurgeAttributes(Folder) = $FFFFFFFF) then Exit;
  FinalBase := FolderFinalPath(Base, False);
  if (FinalBase = '') or (not FolderLevelIsTrusted(Root, FinalBase + '\UltimateUpdater')) or
     (not FolderLevelIsTrusted(Folder, FinalBase + '\UltimateUpdater\service')) then
  begin
    Log('The service folder was left alone: it or its parent is a link, is not owned by Administrators or SYSTEM, or resolves to another path.');
    Exit;
  end;
  if not DelTree(Folder, True, True, True) then
    Log('The service folder could not be removed completely.');
end;

procedure RemoveOwnService;
begin
  if not ServiceInScope then Exit;
  try
    DeleteOwnService;
    RemoveServiceFolder;
  except
    Log('Removing the service failed: ' + GetExceptionMessage);
  end;
end;

{ The tasks the app's Task Scheduler route creates are removed here, through the Task Scheduler COM object, and
  neither by [UninstallRun] nor by starting the app's own exe: an elevated .NET start would inherit the user's
  environment (DOTNET_STARTUP_HOOKS and the like), which any program of that user can set. A task counts only when
  its name starts with "UltimateUpdater " AND its first action starts exactly this installation's exe, so nothing of
  another program or of a portable copy is touched. A per-user uninstall sees the user's own tasks; an elevated
  (per-machine) one every user's tasks of this install folder. Names are collected first, then deleted one by one.
  A failure is logged only: uninstalling never fails because of this. }
function TaskRunsThisExe(const Task: Variant): Boolean;
var
  ActionPath, Own: String;
begin
  Result := False;
  try
    ActionPath := Task.Definition.Actions.Item(1).Path;
    StringChangeEx(ActionPath, '"', '', True);
    Own := ExpandConstant('{app}\{#AppExeName}');
    Result := CompareText(Trim(ActionPath), Own) = 0;
  except
    Result := False;
  end;
end;

procedure RemoveBackgroundTasks;
var
  TaskService, Folder, Tasks, Task: Variant;
  Names: TArrayOfString;
  TaskName: String;
  I, Count: Integer;
begin
  try
    TaskService := CreateOleObject('Schedule.Service');
    TaskService.Connect();
    Folder := TaskService.GetFolder('\');
    Tasks := Folder.GetTasks(1);
    Count := 0;
    SetArrayLength(Names, Tasks.Count);
    for I := 1 to Tasks.Count do
    begin
      Task := Tasks.Item(I);
      TaskName := Task.Name;
      if (Pos('UltimateUpdater ', TaskName) = 1) and TaskRunsThisExe(Task) then
      begin
        Names[Count] := TaskName;
        Count := Count + 1;
      end;
    end;
    for I := 0 to Count - 1 do
    begin
      try
        Folder.DeleteTask(Names[I], 0);
      except
        Log('A background task could not be deleted: ' + GetExceptionMessage);
      end;
    end;
  except
    Log('The background tasks could not be listed: ' + GetExceptionMessage);
  end;
end;

{ Uninstalling while the app runs blocks on files that cannot be deleted, and a silent uninstall has
  nobody to ask. It would wait for ever. So the app is closed first, always.
  An interactive uninstall asks first when the app is installing or cleaning up (the same question
  Setup asks before it replaces a running copy); declining stops the uninstall and leaves the app
  running. A silent uninstall cannot ask and closes it. Deliberately keyed to UninstallSilent only for
  that question: the closing itself never depends on it, because UninstallSilent did not report silent
  runs reliably. That is also why the question is a suppressible one: should a run with
  /SUPPRESSMSGBOXES still not count as silent, the box never waits for a click nobody can give, and the
  answer is the silent one (close the app). The copies are waited for, so their files are free before the
  uninstaller deletes them.

  Closed by PATH, not by image name. taskkill /IM matches every process with that name anywhere on
  the machine, so removing an installed copy also shot down a portable copy running from a stick or
  another folder, possibly in the middle of its own install or cleanup run. Only a copy inside the
  installation folder can hold this uninstall's files, and that is the only one closed. Both names
  are covered because that folder may hold either (portable first, then installed over). }
function InitializeUninstall: Boolean;
begin
  Result := True;
  { A silent uninstall closes the app by design; an interactive one is only re-checked while nobody was asked,
    because a yes to the question below already accepted a busy app. }
  StopRecheckBusy := not UninstallSilent;
  if (not UninstallSilent) and InstallingCopyRuns then
  begin
    StopRecheckBusy := False;
    if SuppressibleMsgBox(CustomMessage('BusyPrompt'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDYES) <> IDYES then
    begin
      Result := False;
      Exit;
    end;
  end;

  { The service holds the exe open: it is stopped first (and started again when this uninstall is called off). }
  StopOwnServiceForFiles;
  if not StopRunningCopies then
  begin
    StartOwnServiceAgain;
    if StopFoundBusy then
    begin
      Log('Uninstall stopped: the app started working after the first check.');
      if not UninstallSilent then
        SuppressibleMsgBox(CustomMessage('UninstallBusyDeclined'), mbError, MB_OK, IDOK);
    end
    else
    begin
      Log('Uninstall stopped: a running copy could not be closed (started as administrator, or by another user).');
      if not UninstallSilent then
        SuppressibleMsgBox(CustomMessage('ElevatedCopyOpen'), mbError, MB_OK, IDOK);
    end;
    Result := False;
  end;
end;

{ Runs before the Restart Manager looks for running applications. Only the app's own self-update, which
  passes /FROMAPP after it has made sure no work is running, skips the busy check. Any other Setup asks
  before it cuts off an install or a cleanup in progress; a silent one cannot ask, so it stops with a
  non-zero exit code and leaves the running app alone. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  { The app's own updater passes /FROMAPP after it made sure nothing runs, so it is never re-checked. For any
    other Setup the busy mutex is looked at once more right before the copies are ended, unless the question
    below already got a yes. }
  StopRecheckBusy := not HasSwitch('/FROMAPP');
  if (not HasSwitch('/FROMAPP')) and InstallingCopyRuns then
  begin
    StopRecheckBusy := False;
    if WizardSilent then
    begin
      Log('Silent Setup stopped: the app is busy (or could not be checked) and Setup was not started by the app.');
      Result := CustomMessage('BusyDeclined');
      Exit;
    end;
    if MsgBox(CustomMessage('BusyPrompt'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) <> IDYES then
    begin
      Result := CustomMessage('BusyDeclined');
      Exit;
    end;
  end;
  { The service holds the exe open and would count as a running copy: it is stopped first, and started again
    after the files are in place (or here, when Setup is called off). }
  StopOwnServiceForFiles;
  if not StopRunningCopies then
  begin
    StartOwnServiceAgain;
    if StopFoundBusy then
    begin
      Log('Setup stopped: the app started working after the first check.');
      Result := CustomMessage('BusyDeclined');
    end
    else
    begin
      Log('Setup stopped: a running copy could not be closed (started as administrator, or by another user).');
      Result := CustomMessage('ElevatedCopyOpen');
    end;
  end;
end;

{ Set by the self-updater so the app it just closed is started again. }
function WantsRelaunch: Boolean;
begin
  Result := ExpandConstant('{param:RELAUNCH|0}') = '1';
end;

{ An installed copy is marked with a file next to the exe, which the app checks at runtime to decide
  between installed and portable data locations. A portable install deliberately omits it. Written right
  after the exe lands, because the [Run] entries start the exe before the post-install step: without the marker
  that run took itself for portable and created a data folder beside the exe. }
procedure WriteInstalledMarker;
begin
  SaveStringToFile(ExpandConstant('{app}\.installed'), '', False);
end;

{ The service is started again only when it ran before Setup stopped it; Setup never creates or enables it. }
procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
    StartOwnServiceAgain;
end;

{ User data is offered only for a per-user uninstall. An elevated uninstall may run under a different account. }
function SafeUserDataPath(const Path: String): Boolean;
var
  I, Segments: Integer;
  Attributes: DWORD;
begin
  Result := False;
  if (Length(Path) < Length('\UltimateUpdater')) or
     (CompareText(Copy(Path, Length(Path)-Length('\UltimateUpdater')+1,
       Length('\UltimateUpdater')), '\UltimateUpdater') <> 0) then Exit;
  Segments := 1;
  for I := 1 to Length(Path) do
    if Path[I] = '\' then Segments := Segments + 1;
  if Segments < 4 then Exit;
  Attributes := GetPurgeAttributes(Path);
  Result := (Attributes <> $FFFFFFFF) and
    ((Attributes and $10) <> 0) and ((Attributes and $400) = 0);
end;

function FolderSize(const Path: String): Int64;
var
  FindRec: TFindRec;
  Child: String;
begin
  Result := 0;
  if FindFirst(AddBackslash(Path) + '*', FindRec) then
  try
    repeat
      if (FindRec.Name <> '.') and (FindRec.Name <> '..') and
         ((FindRec.Attributes and $400) = 0) then
      begin
        Child := AddBackslash(Path) + FindRec.Name;
        if (FindRec.Attributes and $10) <> 0 then
          Result := Result + FolderSize(Child)
        else
          Result := Result + Int64(FindRec.SizeHigh) * 4294967296 + FindRec.SizeLow;
      end;
    until not FindNext(FindRec);
  finally
    FindClose(FindRec);
  end;
end;

function FormatUserDataSize(Size: Int64): String;
var
  Tenths: Int64;
begin
  if Size >= 1073741824 then
  begin
    Tenths := Size div 107374182;
    Result := IntToStr(Tenths div 10) + '.' + IntToStr(Tenths mod 10) + ' GB';
  end
  else
    Result := IntToStr((Size + 1048575) div 1048576) + ' MB';
end;

function PurgeUserData: Boolean;
begin
  Result := DeleteUserData;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  SettingsPath, LogsPath, Sizes: String;
  HasSettings, HasLogs: Boolean;
begin
  { The service (per-machine) and the Task Scheduler tasks go first and never fail the uninstall. }
  if CurUninstallStep = usUninstall then
  begin
    RemoveOwnService;
    RemoveBackgroundTasks;
  end;
  if (CurUninstallStep = usUninstall) and (not UninstallSilent) and (not IsAdminInstallMode) then
  begin
    SettingsPath := ExpandConstant('{userappdata}\UltimateUpdater');
    LogsPath := ExpandConstant('{localappdata}\UltimateUpdater');
    HasSettings := SafeUserDataPath(SettingsPath);
    HasLogs := SafeUserDataPath(LogsPath);
    Sizes := '';
    if HasSettings and HasLogs then
      Sizes := FmtMessage(CustomMessage('PurgeUserDataSizes'), [FormatUserDataSize(FolderSize(SettingsPath)),
        FormatUserDataSize(FolderSize(LogsPath))])
    else if HasSettings then
      Sizes := FmtMessage(CustomMessage('PurgeUserDataSettings'), [FormatUserDataSize(FolderSize(SettingsPath))])
    else if HasLogs then
      Sizes := FmtMessage(CustomMessage('PurgeUserDataLogs'), [FormatUserDataSize(FolderSize(LogsPath))]);
    { A moved data folder is named by a pointer file in the default folder. The pointer is never read and the moved folder is never deleted: the prompt only says so. }
    if HasSettings and FileExists(SettingsPath + '\datapath.txt') then
      Sizes := Sizes + #13#10#13#10 + CustomMessage('PurgeUserDataMoved');
    if HasSettings or HasLogs then
      DeleteUserData := SuppressibleMsgBox(CustomMessage('PurgeUserDataPrompt') + #13#10#13#10 + Sizes,
        mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES;
  end;
  if (CurUninstallStep = usPostUninstall) and PurgeUserData then
  begin
    SettingsPath := ExpandConstant('{userappdata}\UltimateUpdater');
    LogsPath := ExpandConstant('{localappdata}\UltimateUpdater');
    if SafeUserDataPath(SettingsPath) then DelTree(SettingsPath, True, True, True);
    if SafeUserDataPath(LogsPath) then DelTree(LogsPath, True, True, True);
  end;
end;
