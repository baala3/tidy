# Tidy (source)

This is Tidy's private source repo.
The product's public home is [baala3/tidy](https://github.com/baala3/tidy) and [the website](https://baala3.github.io/tidy).
The user-facing README lives in [public/README.md](public/README.md) and is published there.

## Build and test

You need Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
.\build.ps1 -Target test
.\build.ps1 -Target run
```

[CONTRIBUTING.md](CONTRIBUTING.md) explains how the code is laid out, the rules for changes, and how releases reach the public repo.

## License

Proprietary: see [LICENSE](LICENSE).
Third-party licenses are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
