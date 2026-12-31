# Offline regression checks

Run `dotnet run --project tests/Regression -c Release` from the repository root with the .NET 8 SDK. The first restore needs the dependencies in the NuGet cache or network access.

The executable compiles production settings, library and track filtering code. An in-memory credential store, a fake HTTP handler and a synchronous dispatcher keep the checks independent of a Yandex account and WinUI. Settings are written only under a temporary directory. A failed assertion produces a nonzero exit code.

The checks cover the loudness bounds, save retry after a failed rename, the final flush on disposal, preference caching and switching, request authorization and superseded filter results. They do not launch the desktop app.
