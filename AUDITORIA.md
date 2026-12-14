# Auditoría técnica — WinMemoryCleaner-Reloaded

Fecha: 2026-12-13 · Rama auditada: `main` (`93f1e0d`) · Alcance: `src/` completo (≈18.300 líneas C#)

## Resumen ejecutivo

Aplicación WPF de escritorio en **.NET Framework 4.0 / C# 4**. Se ejecuta **elevada** (admin) y opcionalmente como **servicio de Windows con LocalSystem**. Llama a APIs nativas no documentadas (`NtSetSystemInformation`) para vaciar memoria. No hay base de datos, ni web, ni autenticación de usuarios. Por eso las categorías OWASP de inyección SQL, auth o XSS no aplican. El riesgo real está en la **elevación de privilegios**, el **auto-update** y la **integridad del entorno de pruebas**.

Estado general: código defensivo y bien comentado. Compila sin warnings en el proyecto principal (`TreatWarningsAsErrors`). Los **320 tests unitarios pasan**. No hay dependencias NuGet en runtime. Hallazgos principales:

1. **Escalada a SYSTEM (alta):** el servicio LocalSystem ejecuta el `.exe` desde donde esté. Si esa carpeta es escribible por el usuario (portable, Scoop), cualquier proceso del usuario puede sustituir el binario y ejecutar código como SYSTEM.
2. **Los tests modifican la configuración real (alta):** `TestCleanup` llama a `Settings.Reset(true)`, que escribe en `HKLM`. Si los tests corren como admin (el build lo exige), la configuración del usuario vuelve a los valores por defecto. Además, los tests `Integration` vacían la memoria real y tocan servicios y registro. Solo se excluyen en CI; en local se ejecutan por defecto.
3. **Bugs funcionales (media):** se crea un `NotificationService` duplicado y nunca se libera; un `catch` puede abortar la limpieza del Working Set de todos los procesos; la consola muestra mensajes de depuración en Release.
4. **Auto-update (media):** la comprobación de strong-name no prueba autenticidad porque la clave privada `.snk` es pública. Además hay una ventana TOCTOU con el binario descargado en `%TEMP%`.
5. **Mantenibilidad (media/baja):** clases muy grandes, estado global estático y lógica crítica sin tests (`Updater`, `OptimizationPolicy`, `Migrator`, parseo de argumentos).

### Resultado de build, tests y dependencias

| Comando | Resultado |
|---|---|
| `dotnet build src/WinMemoryCleaner.sln` | **Falla** (`CS0115 App.OnStartup`): `dotnet build` no compila XAML en csproj clásico .NET Framework. Es una limitación de la herramienta, no del código. Se usa MSBuild de VS Build Tools, igual que CI. |
| `MSBuild … /p:Configuration=Release` (local) | **Falla** (`MSB3191`): el target `EnsureNet40ReferenceAssemblies` intenta crear `C:\Program Files (x86)\Reference Assemblies\…\v4.0` y exige admin (ver H-09). |
| `MSBuild … /p:Configuration=Release /p:IsCI=true` | **OK**. 0 errores. 1 warning: `CS3021` en `src/Test/Mocker.cs:17`. |
| `dotnet test` | No aplica: NUnit 2.6.4 y csproj clásico. Se usa `nunit-console.exe` como en CI. |
| `nunit-console … /exclude:Integration` | **320 ejecutados, 0 errores, 0 fallos, 0 ignorados** (1,6 s). Los 36 tests `Integration` no se ejecutan a propósito (H-02). |
| `dotnet list package --vulnerable / --outdated` | No aplica: el comando solo admite `PackageReference` y el proyecto usa `packages.config`. Revisión manual contra nuget.org, abajo. |

| Paquete | Versión | Última | Uso | Nota |
|---|---|---|---|---|
| Microsoft.CodeAnalysis.FxCopAnalyzers (+3 relacionados) | 3.3.2 | 3.3.2 | Analizador (solo build) | **Obsoleto**; sustituto: `Microsoft.CodeAnalysis.NetAnalyzers` |
| Microsoft.NETFramework.ReferenceAssemblies.net40 | 1.0.3 | 1.0.3 | Solo build | Al día |
| NUnit / NUnit.Runners | 2.6.4 | 5.0.0 / 3.12.0 | Solo tests | Muy desactualizado (2014). No se distribuye con la app |

No hay CVEs conocidos que afecten al binario distribuido: el `.exe` no lleva dependencias NuGet en runtime.

## Tabla de hallazgos

Severidad: **crítica / alta / media / baja**. Esfuerzo: **S** (<1 h), **M** (1–4 h), **L** (>4 h).

| ID | Sev. | Archivo:línea | Problema | Fix propuesto | Esf. |
|---|---|---|---|---|---|
| H-01 | alta | `src/WindowsService/WinServiceInstaller.cs:27,54` | El servicio se instala con `ServiceAccount.LocalSystem` y apunta al `.exe` en su ubicación actual (`Assembly.Location`). Si la carpeta es escribible por usuarios no admin (portable en Descargas, Scoop en `%USERPROFILE%`), un proceso sin privilegios puede sustituir el binario y ejecutar código como **SYSTEM** al reiniciar el servicio. | Al instalar, comprobar la ACL de la carpeta del exe y rechazar la instalación (con mensaje claro) si un no-admin puede escribir en ella. Alternativa: copiar el exe a `%ProgramFiles%` y registrar esa ruta. Requiere aviso: cambia el comportamiento de `/Install`. | M |
| H-02 | alta | `src/Test/TestCleanup.cs:16`; `src/Test/IntegrationTests.cs` (11 fixtures) | `TestCleanup` llama a `Settings.Reset(true)` → `Settings.Save()` escribe en `HKLM\SOFTWARE\WinMemoryCleaner`. Ejecutados como admin (VS elevado, que el build exige), los tests **borran la configuración real del usuario**. Los tests `Integration` vacían la memoria del sistema y tocan servicios y registro. Solo CI los excluye (`/exclude:Integration`); un `nunit-console` local los lanza. Probable causa del congelamiento del PC en la sesión anterior. | Marcar los fixtures `Integration` con `[Explicit]` para que solo corran si se piden por nombre. Aislar `Settings` en tests: guardar y restaurar el estado del registro, o no persistir durante los tests. | S–M |
| H-03 | media | `src/App.xaml.cs:758` | `Resolve<INotificationService>()` crea un **segundo** `NotificationService`: el DI es transitorio por defecto. Su constructor reemplaza y libera el menú contextual de la bandeja del primero, resetea el icono y nunca se libera (`IDisposable`). Ocurre al mostrar notificaciones de arranque, por ejemplo "actualizado a versión X". | Registrar `INotificationService` como singleton (`Register<…>(true)`) o usar la instancia del `MainViewModel`. Test de regresión: dos `Resolve` devuelven la misma instancia. | S |
| H-04 | media | `src/Service/ComputerService.cs:1036` | En `catch (Win32Exception)` se vuelve a leer `process.ProcessName`. Si el proceso terminó entretanto, lanza `InvalidOperationException` **dentro del catch**. Esa excepción escapa del bucle y aborta la limpieza del Working Set de todos los procesos restantes. | Capturar `processName` antes del `try` y usar la variable local en el `catch`. | S |
| H-05 | media | `src/Core/Logger.cs:328` | Con salida de consola activa (`/Optimize`), `Log()` escribe el mensaje en consola **antes** de comprobar el nivel. En Release se muestran mensajes `Debug` al usuario (p. ej. "FSCTL_… is not supported on volume C:\"). | Comprobar el nivel antes de escribir en consola. Test: con `Level = Information`, un `Debug` no llega a la consola. | S |
| H-06 | media | `src/Core/Updater.cs:280-288`; `src/WinMemoryCleaner.snk` | La verificación de strong-name no prueba autenticidad: el `.snk` (596 bytes) es el **par de claves completo** y es público, aquí y en upstream. Cualquiera puede firmar un exe con el mismo token. La protección real es solo HTTPS + SHA256 del mismo origen (GitHub release). | Documentar la limitación en el código. A medio plazo: firma Authenticode del release y verificación con `WinVerifyTrust`, o una firma separada con clave privada fuera del repo. No se rota el `.snk` sin decisión del dueño: rompe la compatibilidad con upstream. | M–L |
| H-07 | media | `src/Core/Updater.cs:232-239,157` | El exe descargado se verifica en `%TEMP%`, escribible por el usuario. Después, `cmd` lo mueve sobre el binario instalado y lo ejecuta, en un proceso hijo del proceso **elevado**. Entre la verificación y el `move` hay una ventana TOCTOU: un proceso sin privilegios del mismo usuario puede sustituir el archivo. | Descargar a un directorio con ACL restringida (solo admins/SYSTEM, p. ej. bajo `%ProgramData%` con ACL explícita), o volver a verificar el hash justo antes del `move` desde un proceso que tenga el archivo abierto sin compartir escritura. | M |
| H-08 | media | `src/App.xaml.cs:980,1011,1032`; `src/Core/Updater.cs:166` | `schtasks` y `cmd` se lanzan por nombre relativo con `UseShellExecute=false`. `CreateProcess` busca primero en la carpeta del exe. Un `schtasks.exe` o `cmd.exe` plantado allí se ejecuta **elevado**. | Usar rutas absolutas: `Path.Combine(Environment.SystemDirectory, "schtasks.exe")` y `…"cmd.exe"`. Test: el `FileName` generado es absoluto. | S |
| H-09 | media | `src/WinMemoryCleaner.csproj:299-321` | El build local exige admin (`CheckAdministrator`) y copia ensamblados de referencia a `C:\Program Files (x86)\…`: modifica el sistema durante el build. Sin admin falla con `MSB3191`. | Usar `$(NetFramework40NuGetDir)` directamente como `FrameworkPathOverride` / `TargetFrameworkRootPath`, sin copiar a Program Files ni exigir admin. Requiere aviso: cambia el flujo de build. | M |
| H-10 | media | `src/Core/Updater.cs`, `src/Core/OptimizationPolicy.cs`, `src/Core/Migrator.cs`, `src/App.xaml.cs:390` | Lógica crítica **sin tests**: parseo y verificación del checksum del updater, política de auto-optimización (umbral de standby, intervalo y uso de memoria), migración de registro y parseo de argumentos de línea de comandos (`TryParseMemoryAreas`). | Añadir tests unitarios de las partes puras: regex del checksum, `GetMemoryAreas`, `GetDueReason` con `Settings` controlado y parseo de argumentos (extraer a método `internal` + `InternalsVisibleTo` si hace falta). | M |
| H-11 | media | `src/ViewModel/MainViewModel.cs` (2281 l.), `src/App.xaml.cs` (1326 l.), `src/Service/ComputerService.cs:447-755` | Clases demasiado grandes. `ComputerService.Optimize` repite el mismo bloque try/catch/medición 7 veces. `App` mezcla arranque, CLI, tareas programadas, prioridad y apagado. | Refactor incremental: tabla `área → acción` en `Optimize`; extraer `StartupTaskScheduler` y `CommandLineParser` de `App`. Sin cambiar comportamiento. | L |
| H-12 | baja | `src/Core/Settings.cs`, `Logger.cs`, `Localizer.cs`, `Updater.cs`; `DependencyInjection.Container.Resolve` en 6 sitios | Estado global estático y *service locator*. El constructor estático de `Settings` lee y escribe el registro, lo que acopla todos los tests al registro real (causa de H-02). | Introducir una abstracción de almacenamiento (`ISettingsStore`) para poder inyectar uno en memoria en tests. Inyectar dependencias por constructor en lugar de `Resolve`. | L |
| H-13 | baja | `src/ViewModel/MainViewModel.cs:69` | El constructor asigna `FontSize = Settings.FontSize`. El setter llama a `Settings.Save()` y escribe **todo** el registro en cada arranque y en cada test que crea el ViewModel. | Asignar el campo o recurso sin pasar por el setter que guarda. | S |
| H-14 | baja | `src/App.xaml.cs:975-1000` | El XML temporal de la tarea programada no se borra si `schtasks` lanza una excepción (`DeleteFile` no está en `finally`). | Mover `Helper.DeleteFile(tempXmlFile)` a un `finally`. | S |
| H-15 | baja | `src/App.xaml.cs:860` | `(Exception)e.ExceptionObject` puede lanzar `InvalidCastException` dentro del manejador si se lanza un objeto que no es `Exception` (código no CLS). | Usar `as Exception` con fallback a `ToString()`. | S |
| H-16 | baja | `src/App.xaml.cs:426-431` | `OnDispatcherUnhandledException` marca **toda** excepción del hilo UI como manejada: la app sigue en un estado posiblemente inconsistente sin avisar al usuario. | Mantener el comportamiento (evita cierres), pero notificar al usuario la primera vez. Pendiente de decisión. | S |
| H-17 | baja | `src/Core/Settings.cs:440` | `FontSize` (double) se guarda como `REG_SZ` con la cultura actual y se lee con cultura inglesa. Con decimales y cultura con coma (es-ES), "14,5" se leería como 145. Hoy es latente: el slider solo da enteros (12–18). | Guardar con `CultureInfo.InvariantCulture` (`FontSize.ToString(CultureInfo.InvariantCulture)`). | S |
| H-18 | baja | `src/Core/Settings.cs:413-425` | `Save()` borra la clave de la lista de exclusión y luego la recrea: si falla entre medias, la lista se pierde. | Escribir los valores nuevos y borrar solo los sobrantes. | S |
| H-19 | baja | `src/Core/Migrator.cs:20,133-213` | La migración HKCU→HKLM se ejecuta **en cada arranque** y copia valores arbitrarios de HKCU (controlados por el usuario) a HKLM, que lee el servicio SYSTEM. El impacto está limitado: la lectura valida tipos y rangos. | Ejecutar la migración solo una vez (marcar versión migrada en HKLM). Copiar solo nombres de valor conocidos. | S |
| H-20 | baja | `src/Service/ComputerService.cs:831` | En `OptimizeModifiedFileCache`, un fallo de `FlushFileBuffers` lanza y aborta el resto de volúmenes, aunque el comentario dice que los fallos por volumen no detienen el flush. | Registrar el error del volumen y continuar; lanzar al final si hubo errores. | S |
| H-21 | baja | `src/Core/Helper.cs:383-391` | El objeto COM `ShellLink` no se libera (`Marshal.ReleaseComObject`). Además el acceso directo se reescribe en cada arranque. | Liberar en `finally`; crear solo si no existe o si apunta a otra ruta. | S |
| H-22 | baja | `src/Test/packages.config`, `src/packages.config` | NUnit 2.6.4 (2014) y FxCopAnalyzers obsoleto. Impiden `dotnet test` y no tienen soporte. | Migrar a NUnit 3.x (compatible con net40 hasta 3.12/3.13) y a `Microsoft.CodeAnalysis.NetAnalyzers`. Requiere aviso: cambia la infraestructura de tests y CI. | M |
| H-23 | baja | `src/Test/Mocker.cs:17` | Warning `CS3021`: atributo `CLSCompliant` innecesario. | Quitar el atributo. | S |

### Descartados tras verificación (falsos positivos)

| Revisado | Motivo del descarte |
|---|---|
| ~90 `catch { // ignored }` | La gran mayoría son limpieza *best-effort* en `Dispose`, apagado, prioridad de hilos o COM, donde fallar no debe tumbar la app. Están documentados. Solo los de H-04, H-14, H-15 y H-20 tienen efecto real. |
| `App.Navigate(Uri)` con `UseShellExecute` | Solo se invoca con URIs constantes desde el XAML (`NavigateUriCommand`). No hay entrada externa. |
| Inyección en XML de tarea programada | Todos los valores pasan por `SecurityElement.Escape` (`App.xaml.cs:967-972`). |
| Rama `_isRunning` en `OnStartup` (`App.xaml.cs:692-716`) | Parece seguir tras `Shutdown(true)`, pero `Shutdown(true)` llama a `Environment.Exit`. |
| `GetWindowThreadProcessId(...) != ErrorSuccess` | Devuelve el id del hilo (≠0 = éxito). La comparación con 0 es correcta aunque el nombre de la constante confunda. |
| Interbloqueos con `_lockObject` en `MainViewModel` | Solo se toma en hilos de fondo. El hilo UI nunca lo espera y las notificaciones a la bandeja se encolan sin bloquear. |
| `P/Invoke` sin `SetLastError` | Solo faltan en funciones `ntdll`/`dwmapi` que devuelven NTSTATUS/HRESULT, donde es correcto. |
| Secretos en código o configuración | Ninguno, salvo el `.snk` (H-06). CI usa `secrets.*`. |
| async/await, nullable reference types | No aplican: C# 4 / .NET 4.0 (soporte de Windows XP). |
| OWASP: SQL injection, auth, XSS, CSRF | No aplican: no hay base de datos, servidor web ni autenticación. |

## Plan de mejora por fases

Cada fase va en commits pequeños, uno por tema, en la rama `audit/mejoras`. Tras cada grupo: build MSBuild (`IsCI=true`) + `nunit-console /exclude:Integration`.

**Fase A — Seguridad del entorno de pruebas (primero, para poder iterar sin riesgo)**
1. H-02: `[Explicit]` en los fixtures `Integration` y protección del registro real en tests.
2. H-23: quitar el warning `CS3021`.

**Fase B — Seguridad**
3. H-08: rutas absolutas para `schtasks.exe` y `cmd.exe` + test.
4. H-01: comprobación de ACL antes de instalar el servicio. ⚠️ Cambia el comportamiento de `/Install`: necesita tu OK.
5. H-07: directorio de descarga con ACL restringida o re-verificación antes del `move`.
6. H-06: documentar la limitación. Firma Authenticode como propuesta aparte (requiere certificado).

**Fase C — Bugs funcionales**
7. H-03: `NotificationService` singleton + test.
8. H-04: `processName` capturado antes del `try`.
9. H-05: nivel de log antes de escribir en consola + test.
10. H-14, H-15, H-17, H-18, H-20: correcciones pequeñas de errores y robustez, con tests donde sea posible.

**Fase D — Tests de lógica crítica**
11. H-10: tests de `OptimizationPolicy`, checksum del updater, parseo de argumentos y `Migrator`.

**Fase E — Mantenibilidad (opcional, mayor esfuerzo)**
12. H-13, H-19, H-21: limpiezas de bajo riesgo.
13. H-11, H-12: refactor incremental sin cambiar comportamiento.
14. H-09, H-22: build sin admin y actualización de NUnit/analizadores. ⚠️ Cambian el build y CI: necesita tu OK.

## Estado de los hallazgos

Rama `audit/mejoras` (PR #1 del fork). Tras cada grupo: MSBuild sin warnings (`TreatWarningsAsErrors`) y la suite unitaria con `Integration` excluida. Final: **412 tests, 0 fallos** (antes 320), con NUnit 3.14. Sin comentarios en línea nuevos; solo documentación XML.

| ID | Estado | Detalle |
|---|---|---|
| H-01 | **corregido** | `/Install` comprueba propietario y ACL del exe y de su carpeta (`WinServiceInstaller.EnsureSecureLocation`) y se niega si un no-administrador puede cambiarlos + tests sobre ACL en memoria y sobre `%TEMP%`. |
| H-02 | **corregido** | Fixtures `Integration` con `[Explicit]`. `TestCleanup` captura y restaura las claves HKLM en lugar de resetearlas. |
| H-03 | **corregido** | `INotificationService` registrado como singleton + test del contenedor. |
| H-04 | **corregido** | `processName` capturado antes del `try`. Sin test: requiere `EmptyWorkingSet` real sobre procesos. |
| H-05 | **corregido** | El nivel se comprueba antes de escribir en consola (`Logger.IsEnabled`) + tests. |
| H-06 | **parcial (bloqueado)** | Quitado el comentario que daba la strong-name por prueba de origen. La firma Authenticode necesita un certificado (SignPath Foundation o Azure Trusted Signing); sin él no hay nada que verificar en código. |
| H-07 | **corregido** | Descarga en carpeta aleatoria de `%ProgramData%` con ACL protegida + test de la ACL. |
| H-08 | **corregido** | `schtasks.exe` y `cmd.exe` por ruta absoluta (`Helper.GetSystemExecutablePath`) + tests. |
| H-09 | **corregido** | La copia de ensamblados a Program Files y la comprobación de admin solo se hacen en el primer build dentro de Visual Studio. `msbuild` desde consola compila sin admin y sin `IsCI` (verificado en local sin elevar). |
| H-10 | **corregido** | Tests de `OptimizationPolicy`, `Updater.ParseSha256`, `CommandLine`, `StartupTask.CreateTaskXml`, `ComputerService.GetOptimizationSteps`, `Settings` (con store en memoria) y `Migrator` (migración completa y conversión 2.8). |
| H-11 | **corregido** | `ComputerService.Optimize` usa una lista ordenada de `OptimizationStep` en lugar de 7 bloques copiados. `App` delega la tarea de inicio en `StartupTask` y el parseo de argumentos en `CommandLine`. `MainViewModel` mantiene su tamaño: dividirlo exige tests de UI que no existen. |
| H-12 | **corregido** | `Settings` y `Migrator` leen y escriben a través de `ISettingsStore` (`RegistrySettingsStore` por defecto; en memoria en tests). `NotificationService` ya no resuelve `MainViewModel` del contenedor: lanza `OptimizeRequested`. Los `Resolve` restantes están en la raíz de composición (`App`, `ViewModelLocator`, `WinService`). |
| H-13 | **corregido** | El constructor y el reset aplican el recurso de fuente sin guardar el registro. |
| H-14 | **corregido** | XML temporal borrado en `finally`. |
| H-15 | **corregido** | `ExceptionObject` se lee con `as` y fallback a texto. |
| H-16 | **corregido** | La primera excepción de UI muestra una notificación en la bandeja; las siguientes solo se registran. La app sigue abierta como antes. |
| H-17 | **corregido** | `FontSize` se guarda con cultura invariante + test con cultura `es-ES` sobre el store en memoria. |
| H-18 | **corregido** | La lista de exclusión se actualiza en el sitio + tests (sin borrar la clave; borrada solo si queda vacía). |
| H-19 | **corregido** | La migración copia solo los nombres de ajustes conocidos + tests. |
| H-20 | **corregido** | Los errores de flush se acumulan por volumen y se informan al final. |
| H-21 | **corregido** | `ShellLink` liberado con `Marshal.ReleaseComObject`. |
| H-22 | **corregido** | NUnit 2.6.4 → 3.14 (sigue soportando .NET 4.0) y `nunit3-console` 3.22 en CI y en el release. FxCopAnalyzers 3.3.2 → `Microsoft.CodeAnalysis.NetAnalyzers` 9.0.0, con 0 warnings. |
| H-23 | **corregido** | Atributo `CLSCompliant` eliminado. |
