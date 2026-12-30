# Dati e testi di AppLocker per il cliente (piano 073; NF-09, NF-10). Letto con Import-PowerShellDataFile da
# UnderdomeLockdown.psm1 (Get-UdlAppLockerSetting) e passato a New-UnderdomeAppLockerPolicyXml.
# Nessun segreto. I percorsi sono valori di partenza: DA VERIFICARE SUL PC PILOTA con il rapporto dell'Audit
# (Get-UnderdomeAppLockerReport.ps1) e con icacls/accesschk (guida docs/guides/pilot-m6-lockdown.md, paragrafo 3).
#
# Variabili di percorso: AppLocker accetta solo %WINDIR%, %SYSTEM32% (System32 e SysWOW64), %OSDRIVE% e
# %PROGRAMFILES% (Program Files e Program Files (x86)), oltre ai percorsi assoluti. Le variabili dell'utente
# (%USERPROFILE%, %LOCALAPPDATA%, %TEMP%, ...) e %PROGRAMFILES(X86)% non sono supportate: il modulo le rifiuta.
# Mai regole per cartelle del profilo, di ProgramData o temporanee (SC-03, SC-04).
@{
    # --- Gruppi (par. 5.3) ------------------------------------------------------------------------------------------
    # Administrators: consentito tutto in ogni raccolta. Il gruppo dei clienti (ClientGroupName di
    # UnderdomeLockdown.psd1, SID letto sul momento) riceve solo le regole qui sotto.
    AdministratorsSid      = 'S-1-5-32-544'
    # Gruppi di cui il cliente fa parte: mai una regola per loro (passerebbe tutto).
    ForbiddenRuleSids      = @('S-1-1-0', 'S-1-5-32-545', 'S-1-5-11', 'S-1-5-4')

    # --- Edizione di Windows (par. 5.1) --------------------------------------------------------------------------------
    # EditionID che non applicano AppLocker (Home): lo script si ferma. Confronto con -like.
    UnsupportedEditions    = @('Core*')

    # --- Servizio Identità applicazione -------------------------------------------------------------------------------
    # Servizio protetto: il tipo d'avvio si cambia con sc.exe config (Set-Service può essere rifiutato).
    AppIdServiceName       = 'AppIDSvc'
    AppIdServiceStartupType = 'Automatic'

    # --- File (cartella protetta del piano 072: ProgramData\Underdome\Lockdown) -----------------------------------------
    BackupFile             = 'applocker-backup.json'
    PolicyFile             = 'applocker-policy.xml'
    RestorePolicyFile      = 'applocker-restore.xml'

    # --- Underdome (relativi a -InstallRoot) -----------------------------------------------------------------------------
    # Shell e segnaposto, consentiti per Exe e Dll. L'agente gira come SYSTEM e non serve al cliente.
    InstallFolders         = @('Shell', 'SessionHost')

    # --- Windows (raccolte Exe e Dll) --------------------------------------------------------------------------------------
    WindowsFolderPath      = '%WINDIR%\*'
    # Cartelle sotto Windows scrivibili dagli utenti: escluse dalla regola di Windows (Exe e Dll).
    # %SYSTEM32% vale anche per SysWOW64. DA VERIFICARE SUL PC PILOTA con accesschk -w -s -d Users %WINDIR% (o icacls):
    # ogni cartella scrivibile dal cliente trovata in più va aggiunta qui.
    WritableWindowsFolders = @(
        '%WINDIR%\Temp\*'
        '%WINDIR%\Tasks\*'
        '%WINDIR%\tracing\*'
        '%WINDIR%\debug\*'
        '%WINDIR%\Registration\CRMLog\*'
        '%SYSTEM32%\Tasks\*'
        '%SYSTEM32%\Tasks_Migrated\*'
        '%SYSTEM32%\spool\drivers\color\*'
        '%SYSTEM32%\spool\PRINTERS\*'
        '%SYSTEM32%\spool\SERVERS\*'
        '%SYSTEM32%\Microsoft\Crypto\RSA\MachineKeys\*'
        '%SYSTEM32%\FxsTmp\*'
        '%SYSTEM32%\com\dmp\*'
    )
    # Strumenti di Windows vietati al cliente (solo raccolta Exe): per ogni nome il modulo esclude
    # %WINDIR%\<nome> e %SYSTEM32%\<nome> (System32 e SysWOW64). Browser compresi (SC-12).
    # rundll32.exe: DA VERIFICARE in Audit (alcuni componenti lo usano nella sessione dell'utente).
    DeniedWindowsTools     = @(
        'cmd.exe', 'powershell.exe', 'powershell_ise.exe', 'pwsh.exe', 'wscript.exe', 'cscript.exe', 'mshta.exe'
        'regedit.exe', 'regedt32.exe', 'reg.exe', 'regsvr32.exe', 'rundll32.exe', 'msbuild.exe', 'installutil.exe', 'csc.exe'
        'certutil.exe', 'bitsadmin.exe', 'taskmgr.exe', 'explorer.exe', 'control.exe', 'mmc.exe', 'msiexec.exe'
        'schtasks.exe', 'wmic.exe', 'forfiles.exe', 'setx.exe', 'runas.exe', 'cmstp.exe', 'odbcconf.exe', 'hh.exe'
        'pcalua.exe', 'presentationhost.exe', 'wsl.exe', 'bash.exe', 'OpenWith.exe', 'notepad.exe', 'write.exe'
        'msedge.exe', 'iexplore.exe'
        # Piano 079 (I-4): strumenti LOLBAS e delle regole di blocco Microsoft presenti in %WINDIR%/%SYSTEM32%, vietati
        # anche per percorso (doppia difesa con le regole Deny per editore di DeniedMicrosoftBinaries).
        # curl.exe, tar.exe, expand.exe: DA VERIFICARE in Audit (alcuni aggiornatori dei launcher li usano).
        'mavinject.exe', 'curl.exe', 'tar.exe', 'certreq.exe', 'ftp.exe', 'finger.exe', 'SyncAppvPublishingServer.exe'
        'ScriptRunner.exe', 'msdt.exe', 'cmdl32.exe', 'esentutl.exe', 'expand.exe', 'extrac32.exe', 'xwizard.exe', 'regini.exe'
        'resmon.exe', 'perfmon.exe', 'msconfig.exe', 'winrs.exe', 'InfDefaultInstall.exe', 'wslconfig.exe', 'wslhost.exe'
        'lxrun.exe', 'runscripthelper.exe'
    )
    # Strumenti vietati in sottocartelle di Windows (percorsi esatti, solo raccolta Exe).
    DeniedWindowsToolPaths = @(
        '%SYSTEM32%\WindowsPowerShell\v1.0\powershell.exe'
        '%SYSTEM32%\WindowsPowerShell\v1.0\powershell_ise.exe'
        '%SYSTEM32%\wbem\WMIC.exe'
        '%WINDIR%\Microsoft.NET\Framework\v4.0.30319\MSBuild.exe'
        '%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe'
        '%WINDIR%\Microsoft.NET\Framework\v4.0.30319\InstallUtil.exe'
        '%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\InstallUtil.exe'
        '%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe'
        '%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
        '%WINDIR%\Microsoft.NET\Framework\v2.0.50727\MSBuild.exe'
        '%WINDIR%\Microsoft.NET\Framework64\v2.0.50727\MSBuild.exe'
        '%WINDIR%\Microsoft.NET\Framework\v2.0.50727\InstallUtil.exe'
        '%WINDIR%\Microsoft.NET\Framework64\v2.0.50727\InstallUtil.exe'
        '%WINDIR%\Microsoft.NET\Framework\v2.0.50727\csc.exe'
        '%WINDIR%\Microsoft.NET\Framework64\v2.0.50727\csc.exe'
        # Piano 079 (I-4): compilatori e host di .NET Framework (LOLBAS, regole di blocco Microsoft). DA VERIFICARE.
        '%WINDIR%\Microsoft.NET\Framework\v4.0.30319\RegAsm.exe'
        '%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe'
        '%WINDIR%\Microsoft.NET\Framework\v4.0.30319\RegSvcs.exe'
        '%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\RegSvcs.exe'
        '%WINDIR%\Microsoft.NET\Framework\v4.0.30319\vbc.exe'
        '%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\vbc.exe'
        '%WINDIR%\Microsoft.NET\Framework\v4.0.30319\jsc.exe'
        '%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\jsc.exe'
        '%WINDIR%\Microsoft.NET\Framework\v4.0.30319\ilasm.exe'
        '%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\ilasm.exe'
        '%WINDIR%\Microsoft.NET\Framework\v4.0.30319\AddInProcess.exe'
        '%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\AddInProcess.exe'
        '%WINDIR%\Microsoft.NET\Framework\v4.0.30319\AddInProcess32.exe'
        '%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\AddInProcess32.exe'
        '%WINDIR%\Microsoft.NET\Framework\v4.0.30319\AddInUtil.exe'
        '%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\AddInUtil.exe'
        '%WINDIR%\Microsoft.NET\Framework\v4.0.30319\aspnet_compiler.exe'
        '%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\aspnet_compiler.exe'
        '%WINDIR%\Microsoft.NET\Framework\v4.0.30319\Microsoft.Workflow.Compiler.exe'
        '%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\Microsoft.Workflow.Compiler.exe'
        '%WINDIR%\Microsoft.NET\Framework\v4.0.30319\dfsvc.exe'
        '%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\dfsvc.exe'
    )

    # --- Divieti per firma degli strumenti Microsoft (piano 079, I-4; SC-03, SC-04, SC-05) ---------------------------------
    # Per ogni voce il criterio contiene, per il solo gruppo dei clienti, una FilePublisherRule Deny con editore
    # MicrosoftPublisherName, prodotto '*' e BinaryName = nome binario originale (campo OriginalFilename della versione, quello
    # che AppLocker confronta). Una Deny prevale sulle Allow: la copia di cmd.exe in una cartella di libreria non parte.
    # TUTTI I NOMI SONO DA VERIFICARE SUL PC PILOTA con Test-UnderdomeAppLockerDenyList.ps1 (guida, paragrafo 3.1): i valori
    # iniziali sono il nome del file in maiuscolo, ma alcuni nomi originali sono diversi (per esempio pwsh.exe). Una voce
    # sbagliata non vieta nulla (fallisce aperta). Se il nome originale differisce dal nome del file, correggi BinaryName e
    # aggiungi FileName = '<nome del file su disco>' (serve allo script di verifica per trovare il file).
    # Collections: Exe o Dll. Source: Windows (già vietati per percorso dal 073), LOLBAS, MS-block (regole di blocco
    # consigliate da Microsoft).
    # DA VERIFICARE SUL PC PILOTA: oggetto esatto del certificato con Get-AppLockerFileInformation -Path C:\Windows\System32\cmd.exe.
    MicrosoftPublisherName = 'O=MICROSOFT CORPORATION, L=REDMOND, S=WASHINGTON, C=US'
    DeniedMicrosoftBinaries = @(
        @{ BinaryName = 'CMD.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'POWERSHELL.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'POWERSHELL_ISE.EXE'; Collections = @('Exe'); Source = 'Windows' }
        # pwsh.exe (PowerShell 7): il nome binario originale è probabilmente PWSH.DLL (apphost di .NET). DA VERIFICARE SUL PC
        # PILOTA con Test-UnderdomeAppLockerDenyList.ps1 (guida, paragrafo 3.1 punto 7): se la riga è KO con nome letto
        # PWSH.DLL, la voce diventa @{ BinaryName = 'PWSH.DLL'; FileName = 'pwsh.exe'; Collections = @('Exe'); Source = 'Windows' }.
        @{ BinaryName = 'PWSH.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'WSCRIPT.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'CSCRIPT.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'MSHTA.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'REGEDIT.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'REGEDT32.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'REG.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'REGSVR32.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'RUNDLL32.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'MSBUILD.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'INSTALLUTIL.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'CSC.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'CERTUTIL.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'BITSADMIN.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'TASKMGR.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'EXPLORER.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'CONTROL.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'MMC.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'MSIEXEC.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'SCHTASKS.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'WMIC.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'FORFILES.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'SETX.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'RUNAS.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'CMSTP.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'ODBCCONF.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'HH.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'PCALUA.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'PRESENTATIONHOST.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'WSL.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'BASH.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'OPENWITH.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'NOTEPAD.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'WRITE.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'MSEDGE.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'IEXPLORE.EXE'; Collections = @('Exe'); Source = 'Windows' }
        @{ BinaryName = 'MICROSOFT.WORKFLOW.COMPILER.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        @{ BinaryName = 'REGASM.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'REGSVCS.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'VBC.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'JSC.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'ILASM.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'ADDINPROCESS.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        @{ BinaryName = 'ADDINPROCESS32.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        @{ BinaryName = 'ADDINUTIL.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        @{ BinaryName = 'ASPNET_COMPILER.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        @{ BinaryName = 'DFSVC.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'MAVINJECT.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'CURL.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'TAR.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'CERTREQ.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'FTP.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'FINGER.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'SYNCAPPVPUBLISHINGSERVER.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'SCRIPTRUNNER.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'MSDT.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'CMDL32.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'ESENTUTL.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'EXPAND.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'EXTRAC32.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'XWIZARD.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'REGINI.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'RESMON.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'PERFMON.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'MSCONFIG.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'WINRS.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'INFDEFAULTINSTALL.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        @{ BinaryName = 'DOTNET.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        @{ BinaryName = 'CSI.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        @{ BinaryName = 'RCSI.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        @{ BinaryName = 'FSI.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        @{ BinaryName = 'FSIANYCPU.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        @{ BinaryName = 'CDB.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        @{ BinaryName = 'WINDBG.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        @{ BinaryName = 'KD.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        @{ BinaryName = 'NTKD.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        @{ BinaryName = 'NTSD.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        @{ BinaryName = 'DBGHOST.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        @{ BinaryName = 'DBGSVC.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        @{ BinaryName = 'WSLCONFIG.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        @{ BinaryName = 'WSLHOST.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        @{ BinaryName = 'LXRUN.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        @{ BinaryName = 'RUNSCRIPTHELPER.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        @{ BinaryName = 'TEXTTRANSFORM.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        @{ BinaryName = 'VISUALUIAVERIFYNATIVE.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        @{ BinaryName = 'WFC.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        @{ BinaryName = 'BGINFO.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        @{ BinaryName = 'KILL.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        # Rilavoro m2 del piano 079: altri host di codice firmati Microsoft (regole di blocco Microsoft e LOLBAS). DA VERIFICARE.
        @{ BinaryName = 'DNX.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        @{ BinaryName = 'POWERSHELLCUSTOMHOST.EXE'; Collections = @('Exe'); Source = 'MS-block' }
        @{ BinaryName = 'MSXSL.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'IEEXEC.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'TTDINJECT.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'TTTRACER.EXE'; Collections = @('Exe'); Source = 'LOLBAS' }
        @{ BinaryName = 'SYSTEM.MANAGEMENT.AUTOMATION.DLL'; Collections = @('Dll'); Source = 'MS-block' }
        @{ BinaryName = 'MICROSOFT.BUILD.DLL'; Collections = @('Dll'); Source = 'MS-block' }
        @{ BinaryName = 'MICROSOFT.BUILD.FRAMEWORK.DLL'; Collections = @('Dll'); Source = 'MS-block' }
        @{ BinaryName = 'MSBUILD.DLL'; Collections = @('Dll'); Source = 'MS-block' }
        @{ BinaryName = 'LXSSMANAGER.DLL'; Collections = @('Dll'); Source = 'MS-block' }
    )
    # Cartelle in cui Test-UnderdomeAppLockerDenyList.ps1 cerca i file dell'elenco (variabili d'ambiente di Windows, '*' ammesso),
    # oltre ai percorsi di DeniedWindowsToolPaths. Sola lettura. Le ultime voci servono agli strumenti fuori da Windows.
    DenyListSearchFolders  = @(
        '%WINDIR%'
        '%WINDIR%\System32'
        '%WINDIR%\SysWOW64'
        '%WINDIR%\Microsoft.NET\Framework*\v*'
        '%ProgramFiles%\PowerShell\7'
        '%ProgramFiles%\dotnet'
        '%ProgramFiles(x86)%\Microsoft\Edge\Application'
        '%ProgramFiles%\Internet Explorer'
        '%ProgramFiles(x86)%\Internet Explorer'
    )

    # --- Program Files: solo le cartelle dell'elenco (Q126 = A) ---------------------------------------------------------------
    # Collections: raccolte in cui la regola vale (Exe, Dll). Req: requisiti citati nella descrizione della regola.
    # DA VERIFICARE SUL PC PILOTA: percorso d'installazione di ogni launcher e se la cartella è scrivibile dal cliente
    # (icacls "<cartella>"): Steam, per esempio, concede la modifica a Users. Una cartella scrivibile resta consentita
    # solo come "libreria" (rischio residuo accettato, SC-05) oppure si sostituisce con una regola per editore.
    AllowedFolders         = @(
        # Runtime .NET della shell (pubblicata dipendente dal framework, scripts/publish-station.ps1): solo le DLL.
        @{ Name = 'Runtime .NET'; Paths = @('%PROGRAMFILES%\dotnet\*'); Collections = @('Dll'); Req = @('AG-06') }
        # WebView2 per tutta la macchina. DA VERIFICARE: nessuna installazione di WebView2 per utente sul pilota.
        @{ Name = 'WebView2'; Paths = @('%PROGRAMFILES%\Microsoft\EdgeWebView\Application\*'); Collections = @('Exe', 'Dll'); Req = @('AG-06') }
        @{ Name = 'Steam'; Paths = @('%PROGRAMFILES%\Steam\*'); Collections = @('Exe', 'Dll'); Req = @('NF-01') }
        @{ Name = 'Epic Games'; Paths = @('%PROGRAMFILES%\Epic Games\*'); Collections = @('Exe', 'Dll'); Req = @('NF-01') }
        @{ Name = 'Battle.net'; Paths = @('%PROGRAMFILES%\Battle.net\*'); Collections = @('Exe', 'Dll'); Req = @('NF-01') }
        # Riot installa in C:\Riot Games. DA VERIFICARE: se la cartella è scrivibile dagli utenti, spostarla in LibraryFolders.
        @{ Name = 'Riot Client'; Paths = @('%OSDRIVE%\Riot Games\*'); Collections = @('Exe', 'Dll'); Req = @('NF-01') }
        @{ Name = 'Riot Vanguard'; Paths = @('%PROGRAMFILES%\Riot Vanguard\*'); Collections = @('Exe', 'Dll'); Req = @('NF-01', 'AG-11') }
        @{ Name = 'EA app'; Paths = @('%PROGRAMFILES%\Electronic Arts\*'); Collections = @('Exe', 'Dll'); Req = @('NF-01') }
        @{ Name = 'Ubisoft Connect'; Paths = @('%PROGRAMFILES%\Ubisoft\Ubisoft Game Launcher\*'); Collections = @('Exe', 'Dll'); Req = @('NF-01') }
        @{ Name = 'EasyAntiCheat'; Paths = @('%PROGRAMFILES%\EasyAntiCheat\*', '%PROGRAMFILES%\EasyAntiCheat_EOS\*'); Collections = @('Exe', 'Dll'); Req = @('NF-01', 'AG-11') }
        @{ Name = 'BattlEye'; Paths = @('%PROGRAMFILES%\Common Files\BattlEye\*'); Collections = @('Exe', 'Dll'); Req = @('NF-01', 'AG-11') }
    )

    # --- Cartelle delle librerie dei giochi (SC-05, DL-01) -----------------------------------------------------------------------
    # Regola per percorso (Exe e Dll), scrivibili dal cliente per i download: rischio residuo accettato dalla specifica.
    # Percorsi assoluti o con %PROGRAMFILES%/%OSDRIVE%, che finiscono con \*; mai la radice di un disco.
    # DA VERIFICARE SUL PC PILOTA: aggiungere qui le librerie di Steam, Epic, Battle.net, EA e Ubisoft fuori dalle cartelle
    # dei launcher (per esempio 'D:\Games\*', 'D:\SteamLibrary\*').
    LibraryFolders         = @(
        # Warzone installato da Battle.net nella cartella predefinita. DA VERIFICARE sul pilota.
        '%PROGRAMFILES%\Call of Duty\*'
    )

    # --- Editori consentiti (Exe e Dll), Q127 = A ------------------------------------------------------------------------------
    # Regola per firma (vale in qualunque cartella, anche nel profilo): parte solo codice firmato da quell'editore.
    # Mai PublisherName '*'. DA VERIFICARE SUL PC PILOTA: oggetto esatto del certificato con
    # Get-AppLockerFileInformation -Path "<file firmato>" | Select-Object -ExpandProperty Publisher.
    # Altri candidati (solo se l'Audit li mostra, per esempio l'aggiornatore di Battle.net in ProgramData): aggiungerli qui.
    AllowedPublishers      = @(
        @{ Name = 'Discord'; PublisherName = 'O=DISCORD INC., L=SAN FRANCISCO, S=CALIFORNIA, C=US'; ProductName = '*'; BinaryName = '*'; Collections = @('Exe', 'Dll'); Req = @('SC-03') }
    )

    # --- Pacchetti (Appx) consentiti al cliente ---------------------------------------------------------------------------------------
    # Iniziale vuoto: si riempie dal rapporto dell'Audit (eventi 8021). Mai editore '*'; mai Impostazioni, Store, Xbox Game Bar.
    # Formato: @{ Name = '...'; PublisherName = 'CN=...'; ProductName = '<nome del pacchetto>'; BinaryName = '*'; Req = @('SC-03') }
    AllowedPackages        = @()
    # Pacchetti che non vanno mai consentiti (controllo su ProductName, confronto con -like).
    ForbiddenPackages      = @('windows.immersivecontrolpanel', 'Microsoft.WindowsStore', 'Microsoft.XboxGamingOverlay', 'Microsoft.XboxGameOverlay', 'Microsoft.MicrosoftEdge*', 'Microsoft.WindowsTerminal', 'Microsoft.WindowsNotepad', 'Microsoft.PowerShell')

    # --- Controlli sui percorsi del cliente (par. 5.3, criterio 2) ------------------------------------------------------------------
    # Variabili di AppLocker ammesse nei percorsi delle cartelle consentite e delle librerie.
    AllowedPathVariables   = @('%PROGRAMFILES%', '%OSDRIVE%')
    # Frammenti vietati nei percorsi del cliente (confronto senza maiuscole).
    ForbiddenPathFragments = @('%USERPROFILE%', '%LOCALAPPDATA%', '%APPDATA%', '%TEMP%', '%TMP%', '%PROGRAMDATA%', '%PUBLIC%', '%HOT%', '%REMOVABLE%', '%WINDIR%', '%SYSTEM32%', '\Users\', '\ProgramData\', '\Temp\', '\Windows\', '\AppData\')

    # --- Rapporto degli eventi (Get-UnderdomeAppLockerReport.ps1) ------------------------------------------------------------------
    EventLogs              = @(
        'Microsoft-Windows-AppLocker/EXE and DLL'
        'Microsoft-Windows-AppLocker/MSI and Script'
        'Microsoft-Windows-AppLocker/Packaged app-Execution'
        'Microsoft-Windows-AppLocker/Packaged app-Deployment'
    )
    # Evento → esito (8003/8006/8021: in Audit sarebbe stato bloccato; 8004/8007/8022: bloccato).
    EventIds               = @{
        '8003' = 'Audit'
        '8004' = 'Bloccato'
        '8006' = 'Audit'
        '8007' = 'Bloccato'
        '8021' = 'Audit'
        '8022' = 'Bloccato'
    }
    ReportFilePrefix       = 'applocker-report'
    ReportDelimiter        = ';'

    # --- Testi (NF-10) ------------------------------------------------------------------------------------------------------------------
    Messages               = @{
        EditionUnsupported   = 'Edizione di Windows ''{0}'': AppLocker non si applica (serve Pro, Enterprise o Education). Il piano 073 va rivisto (Q125 = B, WDAC) prima del collaudo. Nessuna modifica eseguita.'
        EditionUnknown       = 'Edizione di Windows non leggibile (EditionID): impossibile sapere se AppLocker si applica. Nessuna modifica eseguita.'
        AppLockerUnavailable = 'Il modulo AppLocker di Windows (Get-AppLockerPolicy, Set-AppLockerPolicy) non è disponibile su questo PC. Nessuna modifica eseguita.'
        ClientGroupMissing   = 'Il gruppo ''{0}'' non esiste: esegui prima Set-UnderdomeLockdown.ps1 (piano 072). Nessuna modifica eseguita.'
        ClientGroupSidInvalid = 'SID del gruppo dei clienti non valido o riservato: ''{0}''.'
        MaintainerGroupSidInvalid = 'SID del gruppo dei manutentori non valido o riservato: ''{0}'' (deve essere un gruppo locale S-1-5-21-..., diverso da quello dei clienti).'
        DeniedBinaryRejected = 'Divieto non valido in UnderdomeAppLocker.psd1 (DeniedMicrosoftBinaries): ''{0}'' ({1}). Correggi il file.'
        DenyListPublisherMismatch = 'editore ''{0}'' invece di ''{1}'''
        DenyListBinaryMismatch = 'nome binario ''{0}'' invece di ''{1}'': correggi BinaryName (e FileName) nel psd1'
        DenyListUnsigned     = 'file non firmato: la regola per editore non lo colpisce'
        DenyListUnreadable   = 'informazioni del file non leggibili ({0})'
        DenyListAbsent       = 'nessun file ''{0}'' nelle cartelle cercate (normale se lo strumento non è installato)'
        DenyListSummary      = 'Divieti per editore: {0} OK, {1} KO, {2} ASSENTE. Con almeno un KO correggi UnderdomeAppLocker.psd1 prima dell''Audit.'
        PathRejected         = 'Percorso non ammesso per il cliente in UnderdomeAppLocker.psd1 ({0}): ''{1}'' ({2}). Correggi il file.'
        PublisherRejected    = 'Editore non ammesso per il cliente in UnderdomeAppLocker.psd1 ({0}): ''{1}''. Mai ''*''.'
        PackageRejected      = 'Pacchetto non ammesso per il cliente in UnderdomeAppLocker.psd1 ({0}): ''{1}''.'
        PolicyInvalid        = 'Il criterio AppLocker generato non supera i controlli: {0}. Nessuna modifica eseguita.'
        LibraryFoldersEmpty  = 'Nessuna cartella di libreria in UnderdomeAppLocker.psd1 (LibraryFolders): i giochi installati fuori dalle cartelle dei launcher non partiranno.'
        PolicyUnchanged      = 'Il criterio AppLocker locale è già quello richiesto (modalità {0}): nessuna modifica.'
        PolicyApplied        = 'Criterio AppLocker applicato in modalità {0}. File: ''{1}''. Backup del criterio precedente: ''{2}''.'
        NextStepAudit        = 'Modalità Audit: nulla viene bloccato. Fai le sessioni di prova (guida, paragrafo 3), poi Get-UnderdomeAppLockerReport.ps1.'
        NextStepEnforce      = 'Modalità Applica: fai uscire il cliente (fine sessione) o riavvia, poi le prove della guida, paragrafo 3.'
        ScExeFailed          = 'sc.exe {0} fallito con codice {1}: {2}'
        ServiceMissing       = 'Il servizio ''{0}'' non esiste su questo PC: AppLocker non può funzionare. Nessuna modifica eseguita.'
        BackupMissing        = 'Backup di AppLocker non trovato in ''{0}'': applico un criterio vuoto (nessuna regola) e lascio invariato il tipo d''avvio di AppIDSvc.'
        BackupUnreadable     = 'Backup di AppLocker ''{0}'' non leggibile ({1}): non lo modifico. Controllalo a mano.'
        Restored             = 'Criterio AppLocker ripristinato. Non serve un riavvio; le regole smettono di valere subito (DA VERIFICARE SUL PC PILOTA).'
        BackupArchived       = 'Backup di AppLocker archiviato in ''{0}''.'
        ReportWritten        = 'Rapporto AppLocker: {0} righe da {1} eventi, scritto in ''{2}''.'
        ReportNoEvents       = 'Nessun evento AppLocker dal {0}: rapporto vuoto.'
        ReportSinceFuture    = '-Since ({0}) è nel futuro.'
        OutputFolderUnsafe   = '-OutputPath ''{0}'' non è una cartella utilizzabile ({1}).'
        # Suggerimenti del rapporto (colonna Suggerimento).
        SuggestClientFolderSigned   = 'Cartella del cliente: mai una regola per percorso. Se serve, regola per editore (AllowedPublishers).'
        SuggestClientFolderUnsigned = 'Cartella del cliente, file non firmato: non consentire (aggiornare in manutenzione).'
        SuggestSigned               = 'Firmato: regola per percorso solo se la cartella non è scrivibile dal cliente (icacls), altrimenti per editore.'
        SuggestUnsigned             = 'Non firmato: regola per percorso solo se la cartella non è scrivibile dal cliente (icacls), oppure libreria (LibraryFolders).'
    }
}
