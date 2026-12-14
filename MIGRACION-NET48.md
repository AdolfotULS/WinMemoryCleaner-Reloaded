# Migración a .NET Framework 4.8 y csproj en formato SDK (fase 2)

Migración sin cambios de comportamiento: misma app, mismo exe, otro framework de destino y otro formato de proyecto.

## Estado de partida (`main`, 3.0.18)

- `src/WinMemoryCleaner.csproj` y `src/Test/WinMemoryCleaner.Tests.csproj` en formato antiguo, `TargetFrameworkVersion` v4.0, `LangVersion` 4.
- `packages.config`: `Microsoft.CodeAnalysis.NetAnalyzers` 9.0.0, `Microsoft.NETFramework.ReferenceAssemblies.net40` 1.0.3, `NUnit` 3.14.0, `NUnit.ConsoleRunner` 3.22.0.
- Sin `App.config`: el release publica solo el exe, sin `.exe.config`.
- Polyfill `src/Attribute/CallerMemberNameAttribute.cs` (el atributo no existe en 4.0).
- `Updater.EnableTls` usa casts numéricos porque 4.0 no define `Tls12`/`Tls13`.

## Qué depende de lo que se toca

| Consumidor | Depende de |
| --- | --- |
| Updater de la app (`Constants.App.Repository.AssemblyInfoUri`) | `src/Properties/AssemblyInfo.cs` en `main`, regex `AssemblyVersion("...")]` |
| Updater (`Verify`) | Versión del ensamblado, token de clave pública (`WinMemoryCleaner.snk`), SHA256 publicado |
| `ci.yml`, `release.yml` | `src\bin\Release\WinMemoryCleaner-Reloaded.exe`, `src\Test\bin\Release\WinMemoryCleaner.Tests.dll`, ruta de `nunit3-console.exe` |
| `codeql.yml`, `analyze-dependencies.yml`, `dependency-submission.yml` | `nuget restore` sobre la solución, `packages.config` |
| Scoop, winget, Chocolatey | Nombre `WinMemoryCleaner-Reloaded.exe` y su hash en cada release |

## Pasos

1. Rama `chore/net48-sdk-project` desde `main`.
2. Línea base en `main`: build Release y tests con `--where "cat != Integration"`; guardar versión, nombre, token de clave pública, icono y manifest del exe.
3. csproj de la app y de los tests a `Microsoft.NET.Sdk`, `net48`, `UseWPF`, `UseWindowsForms`, `GenerateAssemblyInfo=false`, `AppendTargetFrameworkToOutputPath=false` (mantiene `bin\Release\`).
4. `packages.config` a `PackageReference`; fuera `Microsoft.NETFramework.ReferenceAssemblies.net40`; dentro `Microsoft.NETFramework.ReferenceAssemblies` (net48) para compilar sin targeting pack.
5. `LangVersion` 7.3. Quitar el polyfill de `CallerMemberNameAttribute` (choca con el tipo real de 4.5+). Casts de TLS por los miembros con nombre (mismas constantes).
6. `App.config` con `supportedRuntime sku=".NETFramework,Version=v4.8"`.
7. Workflows: restore con `msbuild /t:Restore`, runner de NUnit desde la caché global de NuGet, claves de caché sobre los csproj.
8. Docs: README, README.es, CLAUDE.md.
9. Comparar el exe nuevo con la línea base.

## Vuelta atrás

- Antes del merge: cerrar el PR y borrar la rama. `main` no cambia.
- Después del merge y antes de un release: `git revert -m 1 <merge>` en una rama, PR y merge. El exe vuelve a ser net40.
- Después de un release net48: revertir como arriba y subir la versión en `AssemblyInfo.cs` por encima de la publicada (por ejemplo 3.0.20 si salió 3.0.19). El updater solo instala versiones mayores, así que hace falta una versión nueva para que los usuarios vuelvan al exe net40.
- Usuarios bloqueados sin .NET 4.8: el mensaje de arranque enlaza la descarga de .NET 4.8 y el último release net40. No hay datos que migrar: settings y presets siguen en el mismo sitio y formato.

## Cambios del proyecto que no son una traducción 1:1

- `System.Web` como referencia explícita: el compilador de XAML del SDK la necesita para resolver `System.Web.Extensions`. No cambia las referencias del exe.
- Fuera `CodeAnalysisRuleSet=AllRules.ruleset`: solo existe en instalaciones de Visual Studio con Team Tools, y con `dotnet build` daba el warning MSB3884. Comprobado: pasando ese ruleset al compilador el código da 0 diagnósticos, igual que sin él.
- Fuera la target `CleanBinAndObjFolders`: borraba `obj` en cada Clean, y en formato SDK ahí vive la restauración de NuGet, así que Rebuild fallaba.
- Fuera el polyfill `CallerMemberNameAttribute`: con net48 choca con el tipo real (CS0436) y el compilador usa el del framework.
- `packages.lock.json` regenerados para los dos proyectos. CI no restaura en modo bloqueado, para que los PRs de Dependabot que no regeneran el lock no fallen; `analyze-dependencies.yml` los mantiene al día.

## Comparación del exe (Release)

Igual que en `main`: nombre, versión 3.0.18.0, versión de archivo, producto, compañía, copyright, token de clave pública `6B2FEDD337D48392`, MSIL, icono (hash del bitmap), manifest (con `requireAdministrator`), los 32 recursos de localización con sus nombres y las referencias a ensamblados. Solo cambia `TargetFramework`: `.NETFramework,Version=v4.0` → `v4.8`.

## Riesgo: usuarios sin .NET 4.8

- El release publica solo el exe, sin `.exe.config`, y el updater solo reemplaza el exe. El `supportedRuntime` de `App.config` no llega a los usuarios, así que Windows no muestra su aviso de "requiere .NET 4.8".
- El exe compilado contra net48 usa APIs que no existen en 4.0 (`Environment.CurrentManagedThreadId` en los iteradores que genera el compilador, `ClaimsIdentity`). Con solo 4.0 falla en tiempo de ejecución; con 4.5–4.7.2 no está probado.
- Decisión: `Core/FrameworkCheck`, primera línea del constructor de `App`. Lee `HKLM\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full\Release`; si vale menos de 528040 (4.8):
  - Arranque normal en una sesión de usuario: mensaje en inglés con la descarga de .NET 4.8 y el release 3.0.18 (el último para 4.0); ofrece abrir la página de descarga. Sale con código 1150.
  - Servicio, `/Silent`, `/Optimize`, `/Install`, `/Uninstall`, `/Reset`: solo escribe en el log de eventos de Windows y sale con 1150.
  - Solo usa APIs de .NET 4.0, así que corre donde el resto de la app no puede.
- Pendiente para la fase 3: que el updater compruebe el framework antes de instalar una versión que lo requiera.
