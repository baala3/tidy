# Contributing

Tidy deletes files, so deletion safety comes before every other goal.

## Build and test

You need Windows 10 (19041) or later and the [.NET 10 SDK](https://dotnet.microsoft.com/download).
If PowerShell blocks scripts, run them as `powershell -ExecutionPolicy Bypass -File .\build.ps1 -Target test`.

```powershell
.\build.ps1 -Target test    # unit tests
.\build.ps1 -Target run     # build and start the app
.\build.ps1 -Target publish # installers and zips in artifacts\ (needs Inno Setup 6)
```

## Where things live

- `src/Tidy.Core` holds scanning, the safety policy and the deleter. It has no UI.
- `src/Tidy.Core/Catalog/catalog.json` names every cache location Tidy may offer, with its tier and explanation.
- `src/Tidy.Core/Apps/apps.json` lists preinstalled extras, the apps that must never be offered, where common apps keep data their uninstallers leave behind, and the winget packages that update themselves.
- `src/Tidy.Core/Startup/startup.json` lists startup entries Tidy knows, with their tier and note, and the programs that must never be offered on the Startup page.
- `src/Tidy.Core/Safety/DeletionSafetyPolicy.cs` is the allowlist every removal goes through.
- `src/Tidy.App` is the WinUI 3 app.
- `tests/Tidy.Core.Tests` holds the tests. They run against a throwaway profile, never your real folders.
- `site/` is the website, published to GitHub Pages from the public repo (see [Releases and the public repo](#releases-and-the-public-repo)).
  Preview it with `node scripts/build-site.mjs --serve` and open http://localhost:8080.
  Opening `site/index.html` from disk won't have the Safety page, which is generated into `_site/`.

## Rules for changes

- Mark a location Safe to Clean only when it holds nothing but data its app rebuilds by itself.
  If it can hold settings, sign-ins, downloads you chose, projects or history, it is Check First or not offered at all.
- A new cache location needs an entry in `catalog.json` and a matching pattern in `DeletionSafetyPolicy.AllowedPatterns`.
  The catalog only proposes; the policy decides. A test fails if the two disagree.
- Every removal goes through `FileDeleter`, which re-checks the policy at the moment of removal.
  The one exception is the Windows page, which runs only the Disk Cleanup handlers listed in `catalog.json` from the elevated helper and passes them no paths.
  Never add another way to delete files.
- When you switch over one of Tidy's enums, list every case and leave out `default`.
- `main` only changes through pull requests, and CI must pass before one merges.
  Pull requests are squash merged, so the title becomes the commit message.
- Make one fix or one feature per pull request, and open an issue first for anything bigger than a small fix.
- For UI changes, add before and after screenshots in light and dark mode.

## Releases and the public repo

This repo is private.
Users see the public repo [baala3/tidy](https://github.com/baala3/tidy), which holds only what they need: releases, the website, issues and the files in the list below.
Every URL already in the field points there: the updater, `install.ps1`, the installer's support links and the website.

- Pushing a tag like `v1.2.3` runs `release.yml`: it tests, builds the installers and zips, and publishes the release on the public repo.
- `pages.yml` builds the website and pushes it to the public repo's `gh-pages` branch, and copies these files to the public repo's `main`: `public/README.md` as `README.md`, `LICENSE`, `THIRD-PARTY-NOTICES.md`, `SECURITY.md`, `CODE_OF_CONDUCT.md`, `docs/safety-notes.md` and the README's screenshots.
  It runs when any of them change, after each release, and by hand.
- Both use the `PUBLIC_REPO_TOKEN` secret: a fine-grained token for `baala3/tidy` only, with Contents read and write.
  It expires; when it does, publishing fails with a 401 until it is renewed.

## License keys

Tidy Pro keys are checked offline by `Tidy.Core/Licensing/LicenseVerifier.cs`, against the public key built into it.
A key is `TIDY1.<payload>.<signature>`: base64url JSON (`id`, `email`, `edition`, `major`, `date`) and an ECDSA P-256 signature over the part before the last dot.
`node scripts/license-key.mjs sign <private.pem> <email>` makes one by hand, for testing or a replacement.
The private key is never in this repo: it lives in the purchase webhook's secrets and in the owner's password manager.
If it leaks, make a new pair with `node scripts/license-key.mjs keypair`, put the new public key in `LicenseVerifier.cs`, and reissue every key.
