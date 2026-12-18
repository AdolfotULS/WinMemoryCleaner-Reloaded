# Contributing

Thanks for helping. RamSweep is based on [IgorMundstein/WinMemoryCleaner](https://github.com/IgorMundstein/WinMemoryCleaner).

## Issues

Use the templates in this project's [issue tracker](../../issues/new/choose):

- **Bug report**: app and Windows version, steps to reproduce, expected vs. actual result.
- **Feature request**: the problem and your proposed solution.
- **Translation**: new or updated language file.
- **Question**: anything else.

## Pull requests

1. Branch from `main`.
2. Make sure `src/RamSweep.sln` builds in `Release` with no warnings and the unit tests pass (see [Build from source](../README.md#build-from-source)). Do not run the `Integration` tests on a machine you care about. For changes under `rust/`, run `cargo clippy --all-targets -- -D warnings` and `cargo test` there too (set `RAMSWEEP_AS_INVOKER=1` so the test binaries don't ask for administrator rights).
3. Add tests for new code when possible. Changes to the optimization engine must keep the [engineering rules](ENGINEERING.md).
4. Fill out the PR template.

## Versions and releases

Versions are `major.minor.patch`: **major** when the requirements or the downloads change, **minor** for new features, **patch** for bug fixes only. A release is published when `AssemblyVersion` in `src/Properties/AssemblyInfo.cs` is bumped to the next version and `CHANGELOG.md` has its `### x.y.z` entry. Each release publishes the installer `RamSweep-Setup.exe` and the portable `RamSweep.exe` (with `RamSweep.exe.sha256` for the updater), and only the latest release is kept.

Follow the [Microsoft C# coding conventions](https://learn.microsoft.com/en-us/dotnet/csharp/fundamentals/coding-style/coding-conventions) and write clear commit messages.

## Rules

- [Engineering rules](ENGINEERING.md) for the optimization engine
- [Code of Conduct](CODE_OF_CONDUCT.md)
- [Security Policy](SECURITY.md)
- Contributions are licensed under [GPL-3.0](../LICENSE).
