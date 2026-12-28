# Contributing

Thank you for looking into Routebase.AspNetCore. Issues and pull requests are welcome.

## How this repository works

We develop the package in the repository of the Routebase product, and every release writes its source to this repository. So we don't merge pull requests here, because the next release would overwrite them. We review your pull request here and carry an accepted change over with you as co-author. Then we close the pull request and name the release that contains the change.

The API reference page is the one part without its sources. It is built from the frontend of the Routebase product and ships as a finished bundle in `frontend/`. Please open an issue for anything you'd like to see changed on the page.

## Reporting a problem

Open an issue with the version of the package, the version of the .NET SDK and the generator your app uses, which is Microsoft.AspNetCore.OpenApi, Swashbuckle or NSwag. A small project that shows the problem helps us most. Please remove API keys and internal host names from build logs before you post them.

Report a vulnerability by email as described in [SECURITY.md](SECURITY.md), and not in an issue.

## Building and testing

You need the .NET 10 SDK.

```bash
dotnet build Routebase.AspNetCore.slnx
dotnet test tests/Routebase.Tests
```

Packing builds the package for .NET 10 and .NET 11, so it needs the .NET 11 SDK as well.

```bash
dotnet pack src/Routebase.AspNetCore -o dist
```

## Projects

| Folder | Content |
|---|---|
| `src/Routebase.AspNetCore` | The package with the endpoint of the API reference and the MSBuild files in `buildTransitive/` |
| `src/Routebase.AspNetCore.Tool` | The build-time tool that writes the YAML copy and pushes a linked document |
| `src/Routebase.AspNetCore.Tasks` | The MSBuild task that runs the tool |
| `src/Routebase.AspNetCore.Analyzers` | The generator that infers responses, and the analyzers `RBA0001` and `RBA0002` |
| `src/Routebase.AspNetCore.CodeFixes` | The code fixes for both analyzers |
| `src/Routebase.ApiClient` | The connection to the Routebase API, which only a linked build uses |
| `samples` | Four small apps that use the published package |

## Compatibility

The MSBuild properties and items that start with `Routebase`, the build codes `RB1xxx` and the analyzer IDs `RBAxxxx` are a contract. A change to them is a major version.

## License

By contributing you agree that your contribution is licensed under the [MIT license](LICENSE).
