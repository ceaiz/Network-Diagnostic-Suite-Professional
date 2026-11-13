# Releasing

The exact, repeatable process for cutting a release. The version lives in **one place only**:
`Directory.Build.props` (`<Version>`). Everything else (installer name, registry, About page,
User-Agent) is derived from it.

## 1. Bump the version

1. Edit `Directory.Build.props` and set `<Version>X.Y.Z</Version>`.
2. Nothing else needs editing:
   - `.github/workflows/installer.yml` derives the version from the pushed tag and **fails**
     if the tag does not match `Directory.Build.props`.
   - `installer/setup.nsi` receives the version from CI (`-DAPPVERSION=…`); its `0.0.0-local`
     default only applies to untagged local builds.
   - The app reads the assembly version everywhere (About page, update User-Agent, manifests).

## 2. Update the docs

1. Add a `CHANGELOG.md` entry for `X.Y.Z` (date + every user-visible change).
2. Update the "Version X.Y.Z" line and the "What's new" section in `README.md`.
3. Re-run the full test suite and put the **real** numbers into `README.md` and `docs/TESTING.md`.
4. **Docs-accuracy check (release blocker):** verify `docs/LIMITATIONS.md` still matches the
   shipped behavior — dashboard capabilities, report formats, credential storage, and every
   other user-visible claim. A stale limitation is a defect: v1.7.0 shipped Start/Stop
   dashboard control and HTML reports while LIMITATIONS still described the dashboard as
   read-only and HTML as removed. Do not tag until the docs and the build agree.

## 3. Verify locally (optional but recommended)

```bat
dotnet clean NetworkDiagnosticSuiteProfessional.sln
dotnet restore NetworkDiagnosticSuiteProfessional.sln
dotnet build   NetworkDiagnosticSuiteProfessional.sln -c Release
dotnet test    NetworkDiagnosticSuiteProfessional.sln -c Release
```

## 4. Tag and push

```bat
git checkout main
git pull origin main
git tag -a vX.Y.Z -m "X.Y.Z"
git push origin main
git push origin vX.Y.Z
```

The `v*` tag push triggers the **installer** workflow, which:

1. verifies tag version == `Directory.Build.props` version (fails otherwise),
2. restores, builds, and runs the full test suite,
3. publishes the self-contained single-file EXE (`publish\NetworkDiagnosticSuiteProfessional.exe`),
4. compiles the NSIS installer,
5. creates the **SHA-256 checksum** file,
6. attaches both files to the GitHub Release for the tag:

```
NetworkDiagnosticSuite-Setup-X.Y.Z.exe
NetworkDiagnosticSuite-Setup-X.Y.Z.exe.sha256
```

`workflow_dispatch` runs use the `Directory.Build.props` version directly (handy for test builds).

## 5. Verify the release

1. GitHub → **Actions** → *installer* run must be green; the "Determine and verify version" step
   must show the expected version.
2. The Release must contain the `.exe` **and** the `.sha256` file.
3. Verify the checksum locally after downloading:

```bat
certutil -hashfile NetworkDiagnosticSuite-Setup-X.Y.Z.exe SHA256
type NetworkDiagnosticSuite-Setup-X.Y.Z.exe.sha256
```

The two hashes must match.

## 6. CI on every push/PR

The **ci** workflow builds and tests on `windows-latest` and runs the non-GUI test projects
again on `ubuntu-latest`, uploads TRX results, and runs
`dotnet list package --vulnerable --include-transitive` /
`--deprecated`. The job fails when High or Critical vulnerabilities are reported. Dependabot
opens weekly update PRs for NuGet packages and GitHub Actions.

## 7. Code signing (optional, not enabled)

The repository does **not** sign binaries. To sign, obtain a real code-signing certificate,
store the base64-encoded `.pfx` in the `SIGNING_PFX` secret and its password in
`SIGNING_PFX_PASSWORD`, then uncomment the commented "Code signing (optional)" step in
`.github/workflows/installer.yml`. Never commit a certificate or a password.
