# Windows updater verification

The integration suite runs the real Faemyr executables and Inno Setup packages on Windows. It creates separate installation, download and data directories for every run. It never plays audio. Use PowerShell 7.2 or newer and an Inno Setup compiler compatible with `Installer/Faemyr.iss`.

## Build the fixtures

1. Obtain the released 1.0.2 Windows portable ZIP and its matching payload. Verify their provenance and the published checksum before using them. Compile the 1.0.2 `Faemyr.iss` with that payload and `/DTestBuild /DAppVersion=1.0.2`. Supply absolute `/DPayloadDir=…` and `/DReleaseDir=…` values. This test setup suppresses registration. The suite passes `/TASKS=` to suppress its shortcuts.
2. Publish the 1.0.3 app with `-p:DefineConstants=UPDATE_INTEGRATION_TEST` into a fresh verification directory. Supply the release tools and licensing inputs as described in the repository build instructions. Build packages with `Installer/build-installer.ps1 -TestBuild -IncludeTestPortable` and that published directory. Test packages are named `…-Setup-TEST.exe`, `…-Portable-TEST.zip` and `SHA256SUMS-TEST.txt`, which no updater looks for. They are never signed with the update signing key, and a release build refuses an application that contains the fixture hooks. The fixture hooks require a private marker and run directory. Publish distribution binaries with the regular build command, which excludes these hooks.
3. Run the suite with both test packages and the verified baseline ZIP.

```powershell
./Tests/UpdateIntegration.ps1 -BaselinePortable $baselineZip `
    -BaselineSetup $baselineTestSetup -CandidatePackage $candidateFixtureDirectory
```

Each run writes `results.json`, Inno logs and startup reports under its own `.artifacts/update-integration` directory. A nonzero exit code indicates a failed or blocked check. The suite uses real file handles, process termination and NTFS permissions. The low-space and startup crash checks inject faults through the fixture build. The network checks use loopback TCP and exercise the production streaming downloader. A Windows account or environment that prohibits changing ACLs or creating directory junctions cannot verify those cases. Use `-TestFilter` to repeat a matching case during diagnosis and run the full suite for release verification.

The existing `--app-update-test` and `--maintenance-test` checks also run against regular production builds using isolated `FAEMYR_DATA_DIRECTORY` values.

## First upgrade from 1.0.2

Back up Faemyr data before the first upgrade. The lowest-risk portable route is to extract 1.0.3 into a fresh directory and preserve the existing data directory or copy it with both versions closed. For setup installations, close 1.0.2 and run the checksum-verified 1.0.3 installer against the exact existing installation directory.

1.0.2 still performs the initial download and unpack with its own validation. The extracted 1.0.3 portable helper takes over before replacing any program files. The old launcher passed an absolute effective data path, so the helper preserves that path when its original working directory is unavailable. Later updates preserve the original working directory and all three data-directory environment variables.

If an interrupted portable update cannot start Faemyr, close any running Faemyr process and run `.faemyr-transaction\RECOVER.cmd` from that installation. Resolve storage or permission failures before retrying. Keep the transaction folder and backups until recovery succeeds. An older `.faemyr-previous` folder may contain a 1.0.2 backup without a journal. Keep it and recover from a verified copy before trying an in-place update.

An installer failure can leave Windows Setup work pending. The wrapper stops and reports the error if the installer fails or needs a reboot. Portable journal recovery applies to the portable package. A physical power cut, a live GitHub download, and a signed release require separate release checks.
