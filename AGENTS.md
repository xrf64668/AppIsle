# AppIsle project conventions

- Keep the Windows 11 native C# / WinUI 3 client and the light, restrained three-pane design. Preserve the user's files and shortcuts when grouping applications.
- On the owner's development PC, keep the .NET toolchain under the configured DOTNET_ROOT, CLI home under its home subfolder, and NuGet packages and HTTP cache under nuget\packages and nuget\http-cache. Use project-local tools. Do not hardcode local paths in product code or CI.
- Report each completed environment installation or configuration change to the owner for confirmation, including the scope, location and verification result.
- Keep local application lists, paths, user data, screen captures and build artifacts out of Git. Validate the build and tests before publishing.
- The owner requests a GitHub Actions build and preview release after development changes on main. Publish stable tags only when requested.
