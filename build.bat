@echo off
title Ultimate Updater build
setlocal enabledelayedexpansion

rem A double-click run (Explorer starts it as cmd /c) gets a small window that closes itself after a
rem successful build. Automated runs (WU_NOPAUSE=1: CI and the autobuild hook) are never resized or held.
set INTERACTIVE=
if not "%WU_NOPAUSE%"=="1" (
    set "CMDLINE=!CMDCMDLINE!"
    if not "!CMDLINE: /c =!"=="!CMDLINE!" set INTERACTIVE=1
)
if defined INTERACTIVE mode con cols=100 lines=25

rem A test host left over from an earlier run keeps the test assembly locked and fails the next build.
powershell -NoProfile -Command "Get-Process testhost -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith('%~dp0', [StringComparison]::OrdinalIgnoreCase) } | Stop-Process -Force" >nul 2>nul

rem Single authoritative build. ALWAYS builds, tests, publishes both architectures, builds
rem the installer and refreshes dist\, so every run leaves its artifacts in dist\. A "release" argument
rem is still accepted but no longer changes anything.
rem
rem dist\ holds ONLY final artifacts. Publishing writes to build\publish\ first, so a leftover
rem or running file from a previous publish can never masquerade as a fresh artifact.

set ROOT=%~dp0
set DIST=%ROOT%dist
set STAGE=%ROOT%build\publish
set CONFIG=Release

rem Nobody is watching a build: the app must never open a dialog that waits for a click here (one
rem would stop the test step until someone dismissed it).
set WU_UNATTENDED=1
rem === build freshness: check ===
set "BS=%~dp0tools\build-stamp.ps1"
set "BSKEY=exe"
rem The signing setup changes what ends up in dist, so it is part of the freshness key.
set "BSEXTRA=plain"
if defined WU_SIGN_THUMBPRINT set "BSEXTRA=!BSEXTRA!-codesign"
set "BSRELKEY=%UU_SIGNING_KEY%"
if not defined BSRELKEY set "BSRELKEY=%ROOT%.signing\release-key.pem"
if exist "!BSRELKEY!" set "BSEXTRA=!BSEXTRA!-sigkey"
set "BSFRESH="
set "BSFORCE="
if "%FORCE%"=="1" set "BSFORCE=1"
for %%A in (%*) do if /i "%%~A"=="--force" set "BSFORCE=1"
if defined BSFORCE goto :bs_start
if not exist "%BS%" goto :bs_start
for /f "usebackq delims=" %%A in (`powershell -NoProfile -ExecutionPolicy RemoteSigned -File "%BS%" -Check -Project "%~dp0." -Key "%BSKEY%" -Extra "%BSEXTRA%"`) do set "BSFRESH=%%A"
if defined BSFRESH goto :bs_uptodate
:bs_start

rem The icon comes first, so the build below already compiles the final one. The script rewrites a file
rem only when its bytes change: a fresh timestamp alone made the publish compile the whole app again.
echo === icon === [%time:~0,8%]
rem The py launcher picks the newest installed Python; plain python is whatever PATH finds first.
where py >nul 2>nul
if errorlevel 1 (
    python "%ROOT%tools\make-icon.py"
) else (
    py -3 "%ROOT%tools\make-icon.py"
)
if errorlevel 1 goto :error

rem The sources as they are when the build proper starts. Saving the stamp is refused when they
rem changed while it ran (a file edited mid-build would otherwise be stamped as built).
set "BSFP="
if exist "%BS%" for /f "usebackq delims=" %%A in (`powershell -NoProfile -ExecutionPolicy RemoteSigned -File "%BS%" -Fingerprint -Project "%~dp0." -Key "%BSKEY%" -Extra "%BSEXTRA%"`) do set "BSFP=%%A"

echo.
echo === build === [%time:~0,8%]
dotnet build "%ROOT%UltimateUpdater.slnx" -c %CONFIG%
if errorlevel 1 goto :error

rem The UI snapshots are a LOOKING tool, not a correctness gate: WindowLayoutTests renders the real windows
rem to PNGs so a person can see the layout, LiveButtonContrastTests reads real resolved colours through
rem the same renderer, and PressedPixelTests renders every control pressed and counts near-black pixels.
rem All three depend on the machine's state and have been observed to fail for a whole session and then
rem work again on the very same code, so they only WARN. They are almost half the test time, so they run
rem as two halves in separate test hosts in the background while the gate runs; a separate process shares
rem none of the singletons that keep the suite serial inside one host.
set "SNAP=%ROOT%build\snapshots"
if not exist "%ROOT%build" mkdir "%ROOT%build"
del /q "%SNAP%-1.rc" "%SNAP%-2.rc" >nul 2>nul
echo.
echo === ui snapshots + live style checks (not a gate, in the background) === [%time:~0,8%]
start "" /b cmd /c ""%ROOT%tools\run-snapshots.cmd" "%ROOT%tests\UltimateUpdater.Tests\UltimateUpdater.Tests.csproj" %CONFIG% "%SNAP%-1.log" "%SNAP%-1.rc" 1"
start "" /b cmd /c ""%ROOT%tools\run-snapshots.cmd" "%ROOT%tests\UltimateUpdater.Tests\UltimateUpdater.Tests.csproj" %CONFIG% "%SNAP%-2.log" "%SNAP%-2.rc" 2"
set "SNAPSTARTED=1"
set "SNAPWAITS=0"

echo.
echo === test === [%time:~0,8%]
rem Delayed expansion eats the "!" in the filter, and the whole suite ran instead of the gate: so this
rem one command runs with it switched off. endlocal keeps the errorlevel, which is all that is needed here.
rem LiveButtonContrastTests is excluded alongside WindowLayoutTests: it renders through the SAME WpfHarness
rem (ApplicationThemeManager.Apply loads a WPF-UI theme dictionary via a "pack:" URI), so it is exposed to
rem the identical environmentally-flaky registration this project already treats as non-gating.
rem The blame-hang flags kill a test that stops making progress after two minutes and name it. Dump
rem collection is off: the name is the whole point, and a WPF test host dump is hundreds of megabytes.
rem Display!=Shown leaves out every test that shows a real window (trait Display=Shown): it would flash on
rem this screen and steal the focus, so those run on the VM only.
rem --no-build: the solution build above already built the test project.
setlocal disabledelayedexpansion
dotnet test "%ROOT%tests\UltimateUpdater.Tests\UltimateUpdater.Tests.csproj" -c %CONFIG% --no-build --blame-hang --blame-hang-timeout 2min --blame-hang-dump-type none --filter "FullyQualifiedName!~WindowLayoutTests&FullyQualifiedName!~LiveButtonContrastTests&FullyQualifiedName!~PressedPixelTests&Display!=Shown"
endlocal
if errorlevel 1 goto :error

rem Version comes from the csproj alone, so it is read back rather than repeated.
rem token 3 is the value: "  <Version>" | "Version" | "0.1.0" | "/Version"
set VERSION=
for /f "tokens=3 delims=<>" %%v in ('findstr /r "<Version>" "%ROOT%src\UltimateUpdater\UltimateUpdater.csproj"') do set VERSION=%%v
if "%VERSION%"=="" (
    echo ERROR: could not read ^<Version^> from the csproj.
    goto :error
)
echo Version: %VERSION%

rem Inlined rather than a CALL'd subroutine: CALL to a label defined later in the file proved
rem unreliable in this exact script after the tasklist/version FOR /F loops above it (a known
rem cmd.exe quirk around CALL following command-substitution FOR /F): GOTO :error, used
rem everywhere else in this file, is unaffected and keeps working normally.
rem A copy started from dist\ or build\publish\ keeps its exe locked: Windows refuses to delete a
rem running image but allows renaming it. So whatever cannot be deleted is moved into build\stale\
rem (same drive, so the move is a rename) and the folder is cleared anyway; the running copy keeps
rem working from its new place. build\stale\ is swept at the next build, minus anything still running.
if exist "%ROOT%build\stale" rmdir /s /q "%ROOT%build\stale" 2>nul
for %%d in ("%STAGE%" "%DIST%") do (
    powershell -NoProfile -Command "$d='%%~d'; $s='%ROOT%build\stale'; if (Test-Path -LiteralPath $d) { Remove-Item -LiteralPath $d -Recurse -Force -ErrorAction SilentlyContinue }; if (Test-Path -LiteralPath $d) { New-Item -ItemType Directory -Force -Path $s | Out-Null; Get-ChildItem -LiteralPath $d -Recurse -File | ForEach-Object { Move-Item -LiteralPath $_.FullName -Destination (Join-Path $s ([guid]::NewGuid().ToString('N') + '-' + $_.Name)) -ErrorAction SilentlyContinue }; Remove-Item -LiteralPath $d -Recurse -Force -ErrorAction SilentlyContinue }; if (Test-Path -LiteralPath $d) { exit 1 }"
    if errorlevel 1 (
        echo ERROR: could not clear %%d
        echo        A file there is open in another program, for example an Explorer preview.
        goto :error
    )
    mkdir %%d
    if errorlevel 1 (
        echo ERROR: could not create %%d
        goto :error
    )
)

for %%a in (x64 arm64) do (
    echo.
    echo === publish win-%%a === [!time:~0,8!]
    rem Self-contained single file: no runtime prerequisite on the target machine.
    rem PublishTrimmed is deliberately NOT used: WPF does not support it.
    rem IncludeNativeLibrariesForSelfExtract is REQUIRED for the portable exe: without it WPF's native DLLs stay next to
    rem the exe and the "portable" exe dies with DllNotFoundException as soon as it is moved alone.
    rem
    rem PublishReadyToRun precompiles the app's own code: without it every window's code is compiled on
    rem first use, which froze the UI for up to a second the first time a larger window (cleanup, history)
    rem opened.
    rem
    rem PublishReadyToRunComposite=false keeps the runtime's own assemblies as Microsoft ships them, already
    rem precompiled. The self-contained default recompiles the whole runtime into one composite image on
    rem every publish: about 35 seconds more per architecture and about 20 MB more per exe.
    rem
    rem EnableCompressionInSingleFile is deliberately NOT used, so the exe is never mistaken for malware.
    rem It deflate-compresses the whole payload into the exe, which leaves a
    rem file with no readable strings and the entropy profile of a packer, exactly what the generic
    rem machine-learning detections (Trojan:Win64/Lazy!MTB and friends) are built to catch, and the single
    rem most reported cause of false positives on self-contained .NET apps. The exe gets larger; the
    rem installer barely changes, because Inno compresses its payload with LZMA2 itself. Startup is also
    rem marginally faster, because nothing has to be decompressed first.
    dotnet publish "%ROOT%src\UltimateUpdater\UltimateUpdater.csproj" ^
        -c %CONFIG% -r win-%%a --self-contained ^
        -p:PublishSingleFile=true ^
        -p:PublishReadyToRun=true -p:PublishReadyToRunComposite=false ^
        -p:IncludeNativeLibrariesForSelfExtract=true ^
        -p:DebugType=pdbonly ^
        -o "%STAGE%\win-%%a"
    if errorlevel 1 goto :error

    if not exist "%STAGE%\win-%%a\UltimateUpdater.exe" (
        echo ERROR: publish produced no executable for win-%%a.
        goto :error
    )

    rem The installer payload is published a second time WITHOUT self-extraction: WPF's native DLLs then
    rem sit beside the exe in the install folder, instead of being unpacked into a .net folder under the
    rem temp directory, which the unelevated user owns and the elevated worker would reuse. Portable mode
    rem keeps the self-extracting exe above.
    dotnet publish "%ROOT%src\UltimateUpdater\UltimateUpdater.csproj" ^
        -c %CONFIG% -r win-%%a --self-contained ^
        -p:PublishSingleFile=true ^
        -p:PublishReadyToRun=true -p:PublishReadyToRunComposite=false ^
        -p:IncludeNativeLibrariesForSelfExtract=false ^
        -p:DebugType=pdbonly ^
        -o "%STAGE%\installer-win-%%a"
    if errorlevel 1 goto :error

    if not exist "%STAGE%\installer-win-%%a\UltimateUpdater.exe" (
        echo ERROR: installer publish produced no executable for win-%%a.
        goto :error
    )

    rem dist\ ships ONE portable exe, and it is x64: Windows 11 is 64-bit only and
    rem ARM64 users take the installer, which bundles both. The arm64 publish still happens above so the
    rem installer can carry it, but it is sourced straight from build\publish\ and never lands in dist\.
    rem Named "UltimateUpdater.exe" - fixed, no version, architecture or "Portable" in the name:
    rem it is always x64, and each GitHub Release keeps its own copy under its own tag, so
    rem nothing collides across versions.
    if /i "%%a"=="x64" (
        copy /y "%STAGE%\win-%%a\UltimateUpdater.exe" "%DIST%\UltimateUpdater.exe" >nul
        if errorlevel 1 (
            echo ERROR: could not copy the win-%%a executable into dist.
            goto :error
        )
    )

    rem The .pdb deliberately stays in build\publish\ and out of dist\. Symbols embed absolute source
    rem paths from this machine, and dist\ is the folder that gets uploaded on release. They remain
    rem next to the published exe, where crash analysis can still find them.
)

echo.
echo === signing === [%time:~0,8%]
rem Signing is what actually stops a scanner from treating this as an unknown binary, and it is the one
rem measure that works for every user rather than only for the ones who click through the warning. It is
rem opt-in because it needs a certificate: set WU_SIGN_THUMBPRINT to the SHA1 thumbprint of a code signing
rem certificate in the current user's store and every artifact is signed and timestamped. Nothing about the
rem certificate is ever written into the repository: the thumbprint alone selects it, the private key never
rem leaves the store, and no password appears on a command line.
rem
rem Without it the build carries on and says so: an unsigned build is still a correct build, and refusing to
rem produce one would leave the project with no artifacts at all until a certificate is bought.
if not defined WU_SIGN_THUMBPRINT goto :nosign

set SIGNTOOL=
for /f "delims=" %%i in ('where signtool 2^>nul') do set "SIGNTOOL=%%i"
rem dir refuses a wildcard in the middle of a path, so the version folders are walked with for /d. They come
rem in ascending order and the last hit wins, which is the newest SDK; x64 is taken before arm64.
set "SDKBIN=%ProgramFiles(x86)%\Windows Kits\10\bin"
if not defined SIGNTOOL if exist "%SDKBIN%\x64\signtool.exe" set "SIGNTOOL=%SDKBIN%\x64\signtool.exe"
if not defined SIGNTOOL for /d %%V in ("%SDKBIN%\10.*") do if exist "%%~V\x64\signtool.exe" (set "SIGNTOOL=%%~V\x64\signtool.exe") else if exist "%%~V\arm64\signtool.exe" set "SIGNTOOL=%%~V\arm64\signtool.exe"
if defined SIGNTOOL goto :havesigntool
echo ERROR: WU_SIGN_THUMBPRINT is set but signtool.exe was not found ^(install the Windows SDK^).
goto :error

:havesigntool
if not defined WU_SIGN_TIMESTAMP_URL set "WU_SIGN_TIMESTAMP_URL=http://timestamp.digicert.com"
echo Using "%SIGNTOOL%"
rem The staged executables are signed BEFORE the installer is built, so the installer carries signed
rem payloads rather than wrapping unsigned ones.
"%SIGNTOOL%" sign /sha1 %WU_SIGN_THUMBPRINT% /fd SHA256 /td SHA256 /tr "%WU_SIGN_TIMESTAMP_URL%" "%STAGE%\win-x64\UltimateUpdater.exe" "%STAGE%\win-arm64\UltimateUpdater.exe" "%STAGE%\installer-win-x64\UltimateUpdater.exe" "%STAGE%\installer-win-arm64\UltimateUpdater.exe"
if errorlevel 1 goto :error

rem dist\ took its copy inside the publish loop, before this ran: refresh it so the shipped portable
rem executable is the signed one.
copy /y "%STAGE%\win-x64\UltimateUpdater.exe" "%DIST%\UltimateUpdater.exe" >nul
if errorlevel 1 goto :error
goto :signdone

:nosign
echo No WU_SIGN_THUMBPRINT set: artifacts stay unsigned.

:signdone

rem The licence texts of everything bundled in the exe travel beside the portable exe; the installer
rem carries the same file into the install folder from the repository root.
if not exist "%ROOT%THIRD-PARTY-NOTICES.txt" (
    echo ERROR: THIRD-PARTY-NOTICES.txt is missing from the repository root.
    goto :error
)
copy /y "%ROOT%THIRD-PARTY-NOTICES.txt" "%DIST%\THIRD-PARTY-NOTICES.txt" >nul
if errorlevel 1 goto :error

echo.
echo === installer === [%time:~0,8%]
rem winget installs Inno Setup per USER by default, which puts it nowhere near PATH. Looking only at
rem PATH meant a release quietly shipped without its installer on a machine that has the tool.
set "PF86=%ProgramFiles(x86)%"
set ISCC=
for /f "delims=" %%i in ('where iscc 2^>nul') do set "ISCC=%%i"
if not defined ISCC if exist "%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe" set "ISCC=%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe"
if not defined ISCC if exist "%PF86%\Inno Setup 6\ISCC.exe" set "ISCC=%PF86%\Inno Setup 6\ISCC.exe"
if not defined ISCC if exist "%ProgramFiles%\Inno Setup 6\ISCC.exe" set "ISCC=%ProgramFiles%\Inno Setup 6\ISCC.exe"

set "NOSETUP="
if not defined ISCC (
    if "%WU_RELEASE%"=="1" (
        echo ERROR: WU_RELEASE=1 but Inno Setup ^(ISCC.exe^) was not found, so this build could not be shipped.
        goto :error
    )
    rem No Setup in dist means the build is incomplete: no freshness stamp is saved below, so the next plain run
    rem builds again once Inno Setup is installed instead of reporting "up to date".
    set "NOSETUP=1"
    echo WARNING: Inno Setup ^(ISCC.exe^) not found: skipping the installer and not marking this build up to date.
) else (
    echo Using "%ISCC%"
    rem Compiled outside dist and moved in finished: anything that opens a new exe the moment it
    rem appears in dist (an open Explorer window reading its icon, a sync client) held the half
    rem written Setup and failed the compile with "file in use".
    if exist "%ROOT%build\setup-out" rmdir /s /q "%ROOT%build\setup-out"
    "%ISCC%" /O"%ROOT%build\setup-out" /DAppVersion=%VERSION% "%ROOT%installer\UltimateUpdater.iss"
    if errorlevel 1 goto :error
    move /y "%ROOT%build\setup-out\UltimateUpdater-Setup-%VERSION%.exe" "%DIST%\" >nul
    if errorlevel 1 goto :error
)

rem And the installer itself, which is the file most users actually download.
if not defined WU_SIGN_THUMBPRINT goto :nosignsetup
if not exist "%DIST%\UltimateUpdater-Setup-%VERSION%.exe" goto :nosignsetup
"%SIGNTOOL%" sign /sha1 %WU_SIGN_THUMBPRINT% /fd SHA256 /td SHA256 /tr "%WU_SIGN_TIMESTAMP_URL%" "%DIST%\UltimateUpdater-Setup-%VERSION%.exe"
if errorlevel 1 goto :error
:nosignsetup

rem Transition copy: installed versions older than the rename look for "Setup-UltimateUpdater-<version>.exe" and
rem would otherwise find no update. It is copied AFTER the signing above so both files are byte-identical, and
rem it gets its own checksum line and signature like the new name below. Dropped once no supported release
rem still looks for the old name.
if not exist "%DIST%\UltimateUpdater-Setup-%VERSION%.exe" goto :nooldname
copy /y "%DIST%\UltimateUpdater-Setup-%VERSION%.exe" "%DIST%\Setup-UltimateUpdater-%VERSION%.exe" >nul
if errorlevel 1 (
    echo ERROR: could not write the old-name copy of the installer.
    goto :error
)
:nooldname

echo.
echo === checksums === [%time:~0,8%]
rem One SHA256SUMS.txt over every shipped artifact; the self-updater verifies against it.
rem Get-FileHash is used rather than certutil, whose output is localized and would break parsing.
rem The first line names the version. The file is signed, so the app can tell this release's digests from an
rem older signed release re-published under a newer tag.
set "UU_SUMS_DIST=%DIST%"
set "UU_SUMS_VERSION=%VERSION%"
powershell -NoProfile -Command ^
    "$d = $env:UU_SUMS_DIST; $l = @('# version ' + $env:UU_SUMS_VERSION); $l += Get-ChildItem -LiteralPath $d -Filter '*.exe' | Where-Object { $_.Extension -eq '.exe' } | ForEach-Object { '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name }; $l | Set-Content -LiteralPath (Join-Path $d 'SHA256SUMS.txt') -Encoding ascii"
if errorlevel 1 goto :error
if not exist "%DIST%\SHA256SUMS.txt" (
    echo ERROR: no checksum file was produced.
    goto :error
)

echo.
echo === release signatures === [%time:~0,8%]
rem Every exe and SHA256SUMS.txt gets a <name>.sig made with the release key (ECDSA P-256), which the app
rem checks before it installs an update. The private key sits in the gitignored .signing folder; UU_SIGNING_KEY
rem points at another key file (used to try this step with a throwaway key). No key: the build goes on, unsigned,
rem unless WU_RELEASE=1 marks it as a release build, where a missing key is an error.
set "SIGNKEY=%UU_SIGNING_KEY%"
if not defined SIGNKEY set "SIGNKEY=%ROOT%.signing\release-key.pem"
if not exist "%SIGNKEY%" (
    if "%WU_RELEASE%"=="1" (
        echo ERROR: WU_RELEASE=1 but no release key was found at %SIGNKEY%, so this build could not be shipped.
        goto :error
    )
    echo WARNING: Unsigned build: no release key found, so the app will refuse this build as an update.
    goto :releasesigndone
)
where py >nul 2>nul
if errorlevel 1 (
    echo ERROR: signing needs Python with the cryptography package, but py was not found.
    goto :error
)
py -3 -c "import cryptography" >nul 2>nul
if errorlevel 1 (
    echo ERROR: signing needs the Python cryptography package ^(py -3 -m pip install cryptography^).
    goto :error
)
py -3 "%ROOT%tools\sign-release.py" "%DIST%" --key "%SIGNKEY%"
if errorlevel 1 (
    echo ERROR: signing the release files failed.
    goto :error
)
:releasesigndone

rem The snapshot runs only read the test project's output, so publishing and the installer go ahead while
rem they render; they are collected here, at the end.
rem No parenthesised if-block here: one of those once swallowed the section after it and the build
rem silently produced a Setup with an empty version in its name. GOTO instead: the same reason this file
rem avoids CALL throughout: a called label runs in its own scope, and an errorlevel set inside it does not
rem reliably reach the caller. ping is the wait because timeout.exe refuses to run with redirected input,
rem which every automated run has.
echo.
echo === waiting for the ui snapshots === [%time:~0,8%]
:snapshots_wait
if not exist "%SNAP%-1.rc" goto :snapshots_sleep
if exist "%SNAP%-2.rc" goto :snapshots_read
:snapshots_sleep
rem Bounded (about 15 minutes): a job that died without writing its .rc must not hang the build.
set /a SNAPWAITS+=1
if !SNAPWAITS! gtr 450 goto :snapshots_warn
ping -n 3 127.0.0.1 >nul
goto :snapshots_wait
:snapshots_read
type "%SNAP%-1.log"
type "%SNAP%-2.log"
findstr /x /c:"ok" "%SNAP%-1.rc" >nul
if errorlevel 1 goto :snapshots_warn
findstr /x /c:"ok" "%SNAP%-2.rc" >nul
if not errorlevel 1 goto :snapshots_done
:snapshots_warn
echo.
echo WARNING: the UI snapshot/live-style renders did not pass: that part was NOT verified this run.
echo          The build continues; look at tests\...\ui-snapshots\ or re-run to check the UI.
:snapshots_done
rem errorlevel survives until something else sets it, so a failed snapshot run would make the NEXT
rem "if errorlevel 1 goto :error" fire and abort a perfectly good build. Clear it deliberately.
ver > nul

echo.
echo Artifacts in %DIST%
type "%DIST%\SHA256SUMS.txt"

echo.
rem === build freshness: save (every final file in dist: exes, signatures, checksums) ===
set "BSART=dist\UltimateUpdater.exe"
for %%f in ("%DIST%\*.exe" "%DIST%\*.sig" "%DIST%\SHA256SUMS.txt" "%DIST%\THIRD-PARTY-NOTICES.txt") do if /i not "%%~nxf"=="UltimateUpdater.exe" set "BSART=!BSART!,dist\%%~nxf"
set "BSEXPECT="
if defined BSFP set "BSEXPECT=-Expect !BSFP!"
if not defined NOSETUP if exist "%BS%" powershell -NoProfile -ExecutionPolicy RemoteSigned -File "%BS%" -Save -Project "%~dp0." -Key "%BSKEY%" -Extra "%BSEXTRA%" -Artifact "!BSART!" !BSEXPECT! >nul 2>&1
echo BUILD OK: artifacts are in dist\.
if defined INTERACTIVE "%SystemRoot%\System32\timeout.exe" /t 10
endlocal
exit /b 0

:error
rem The background snapshot jobs hold the test output DLLs and would write their .rc into the next
rem run, so a failed build waits for them (bounded) instead of leaving them behind.
if not defined SNAPSTARTED goto :error_report
echo.
echo Waiting for the background UI snapshot run to end...
set "SNAPWAITS=0"
:error_wait
if exist "%SNAP%-1.rc" if exist "%SNAP%-2.rc" goto :error_report
set /a SNAPWAITS+=1
if !SNAPWAITS! gtr 450 goto :error_report
ping -n 3 127.0.0.1 >nul
goto :error_wait
:error_report
echo.
echo BUILD FAILED
rem Keep a double-clicked window open on failure so the error stays readable (INTERACTIVE, set at the
rem top); an automated run or one started from an existing console never waits here.
if defined INTERACTIVE pause
endlocal
exit /b 1

:bs_uptodate
for %%F in ("%BSFRESH%") do echo Build is up to date ^(last build %%~tF^), nothing to do: %%~fF
if defined INTERACTIVE "%SystemRoot%\System32\timeout.exe" /t 10
endlocal
exit /b 0
