# RamSweep: limpiador de RAM gratis para Windows 11 y 10

[English](README.md) · **Español**

[![Release](https://img.shields.io/github/v/release/AdolfotULS/ram-sweep?style=for-the-badge&color=2ea44f)](https://github.com/AdolfotULS/ram-sweep/releases/latest) [![CI](https://img.shields.io/github/actions/workflow/status/AdolfotULS/ram-sweep/ci.yml?branch=main&style=for-the-badge&label=CI)](https://github.com/AdolfotULS/ram-sweep/actions/workflows/ci.yml) [![Windows](https://img.shields.io/badge/WINDOWS-10%20%7C%2011-blue?style=for-the-badge)](#qué-limpia) [![License](https://img.shields.io/github/license/AdolfotULS/ram-sweep?style=for-the-badge)](/LICENSE)

**Limpiador de RAM gratuito para Windows 10 y 11.** RamSweep libera memoria (lista en espera, working set, caché de archivos, páginas modificadas y más) con llamadas documentadas a la API de Windows. Dos descargas: un instalador o un solo `.exe` portable. Código abierto.

[![Ventana principal de RamSweep: áreas de memoria, perfiles y el botón Optimizar](./docs/assets/images/main-window.png)](https://adolfotuls.github.io/ram-sweep/)

**[Descargar el instalador](https://github.com/AdolfotULS/ram-sweep/releases/latest/download/RamSweep-Setup.exe)** · [Portable](https://github.com/AdolfotULS/ram-sweep/releases/latest/download/RamSweep.exe) · [Sitio web](https://adolfotuls.github.io/ram-sweep/) · [Changelog](/CHANGELOG.md) · [Línea de comandos](#línea-de-comandos) · [Compilar](#compilar-desde-el-código)

## Novedades

Todo lo que sigue es nuevo desde la versión 3.0.8 del proyecto en el que se basa RamSweep (ver [Créditos](#créditos)). El detalle completo está en el [changelog](/CHANGELOG.md) (en inglés).

### Correcciones

- **Vaciado de caché que funciona.** System File Cache y Modified File Cache usaban códigos `FSCTL` incorrectos. El vaciado de la caché de archivos modificados ya no se detiene en el primer volumen que falla.
- **Sin bloqueos ni fugas.** Se corrigieron el bloqueo del icono de la bandeja, las carreras al cerrar, un bucle de espera activa del monitor y fugas de handles de procesos y nativos.
- **Resiste el uso real.** El icono de la bandeja vuelve tras reiniciar el Explorador y el atajo de teclado tras la hibernación. El recorte del Working Set ya no se detiene si un proceso termina a mitad del recorrido.
- **La configuración se conserva.** Guardar ya no puede perder la lista de exclusión. La app ya no reescribe toda la configuración al iniciar. Reset y Siempre visible funcionan como se espera.

### Seguridad

- **Actualizaciones verificadas.** El actualizador comprueba la versión, la firma de nombre seguro (strong-name) y un SHA256 obligatorio. Descarga en una carpeta que solo los administradores pueden modificar.
- **Sin secuestro de rutas.** `schtasks` y `cmd` se inician desde la carpeta de Windows, nunca desde la carpeta de la app.
- **Instalación segura del servicio.** `/Install` se niega a instalar si el `.exe` está en una carpeta que pueden modificar usuarios sin privilegios de administrador, porque el servicio se ejecuta como SYSTEM.
- **Migración segura.** Solo se copian ajustes conocidos desde el registro del usuario.

### Funciones

- **Optimizar al iniciar una app.** Libera memoria para un juego o una herramienta pesada en cuanto se abre ([upstream #109](https://github.com/IgorMundstein/WinMemoryCleaner/issues/109)).
- **Proteger las apps en uso.** Las optimizaciones automáticas no tocan la app en primer plano, las apps con una ventana visible o que reproducen sonido, las usadas en los últimos 2 minutos ni sus procesos auxiliares, así nada de lo que usas se traba ([upstream #131](https://github.com/IgorMundstein/WinMemoryCleaner/issues/131)).
- **Optimización automática más inteligente.** Se omite mientras hay una app a pantalla completa. La lista standby solo se vacía por encima del tamaño que elijas. Solo recorta apps inactivas desde hace un rato, espera más cuando una pasada libera poco y no actúa mientras las apps leen memoria del disco.
- **Reacciona a la presión real.** La optimización automática por uso de memoria empieza en cuanto Windows avisa de poca memoria.
- **Mantenimiento en ausencia** (opcional). Mientras no estás y la memoria escasea, se recortan las apps inactivas; se detiene en cuanto tocas el teclado o el ratón.
- **Modo eficiencia para apps de fondo ocupadas** (opcional). Las apps de fondo que acaparan la CPU mientras trabajas bajan de prioridad, pasan al modo de eficiencia de Windows y a prioridad de memoria baja hasta que se calman, y siempre se restauran.
- **Modo automático seguro.** Activado por defecto: las optimizaciones automáticas nunca vacían la lista modificada ni la caché del registro, nunca combinan páginas y solo vacían la standby de baja prioridad salvo que la memoria esté casi llena. Los Working Sets se recortan al final, después de las cachés, para que las apps no vuelvan a leer del disco la memoria recién recortada.
- **Windows 11.** Detección de la compilación, modo de eficiencia EcoQoS en prioridad baja, estadísticas de memoria comprimida y de las listas standby y modificada.
- **Tema claro.** Contraste WCAG AA. Sistema, oscuro o claro, sin reiniciar.
- **Ejecución sin ventana.** `/Optimize[:áreas]`, `/Silent`, `/DryRun`, `/Pause[:minutos]` y `/Resume`.
- **Ligera en la bandeja.** Con la ventana cerrada solo queda en el área de notificación un proceso pequeño en Rust (unos pocos MB) que lleva el icono, el atajo y las optimizaciones automáticas. La ventana se abre al hacer clic en el icono.
- **Pausa y silencio.** Pausa la optimización automática una hora desde la bandeja. Sin notificaciones de Windows durante juegos, presentaciones o Asistente de concentración.
- **Resultados honestos.** La memoria libre ganada y el cambio de memoria disponible se muestran por separado. El botón Optimizar muestra cuánto puede liberar en ese momento.
- **Pestaña Apps.** Las apps abiertas agrupadas por nombre con su memoria, un filtro, un interruptor Proteger que comparte la lista de exclusión y un botón Liberar memoria por app.
- **Estado del sistema.** Compresión de memoria, memoria comprometida, archivo de paginación, pools del kernel y SysMain, con avisos, y un botón Exportar diagnóstico para reportar errores.
- **Registros legibles por máquina.** Las entradas del Visor de eventos son una línea de JSON con Event IDs estables, iguales en todos los idiomas.
- **Ventana en pestañas.** Memoria, Automatización, Icono de la bandeja, Configuración y Aplicaciones, con los perfiles arriba y las barras de memoria y el botón Optimizar siempre abajo. Listas de procesos como etiquetas que se quitan con un clic. El modo compacto deja el selector de perfil junto a Optimizar. Las traducciones largas pasan a otra línea en vez de cortarse, y cada control tiene nombre para los lectores de pantalla.
- **Selector de color de la bandeja.** Elige cualquier color del icono de la bandeja con un cuadrado de saturación y brillo, una barra de tono, las cinco muestras por defecto o un código `#RRGGBB`. Funciona con el teclado (flechas, Enter, Escape), y Restablecer vuelve al color por defecto. Los colores guardados por versiones anteriores se leen igual.
- **Mejor interfaz.** Descripción emergente por área de memoria (traducida), último resultado en el botón Optimizar, excluir apps eligiendo su `.exe`, la ventana se abre donde la dejaste y texto más nítido en la bandeja con alta densidad de píxeles.
- **Sigue a Windows.** El tamaño de letra sigue el tamaño de texto de Windows salvo que elijas el tuyo, y el primer arranque usa el idioma de Windows.
- **Idiomas.** Se agregaron tamil y serbio en cirílico y latino por separado, y se actualizó el coreano. 32 en total.

### Ingeniería

- Proyecto de tests unitarios con NUnit 3; los tests de integración solo se ejecutan a pedido. Las capturas de pantalla se generan con un test.
- Refactorizaciones: configuración detrás de `ISettingsStore`, optimizaciones como lista ordenada de pasos, análisis de la línea de comandos y tarea de inicio fuera de `App`.
- CI reforzada: acciones fijadas por versión y permisos mínimos. Analizadores .NET con soporte. Compilación por línea de comandos sin derechos de administrador.
- Proceso del área de notificación y motor de memoria en Rust (`rust/`), incluidos dentro de `RamSweep.exe`.
- Cada versión publica dos archivos, el instalador `RamSweep-Setup.exe` y el portable `RamSweep.exe`, más `RamSweep.exe.sha256` para el actualizador. Las versiones siguen `mayor.menor.parche` (ver el [changelog](/CHANGELOG.md)). Este repositorio también es un bucket de Scoop.
- Se quitaron los avisos de donación.

## Capturas

| Automatización | Colores del icono de la bandeja |
| :---: | :---: |
| ![](./docs/assets/images/main-window-automation.png) | ![](./docs/assets/images/color-picker.png) |
| **Configuración** | **Modo compacto** |
| ![](./docs/assets/images/main-window-settings.png) | ![](./docs/assets/images/main-window-compact.png) |
| **Apps** | **Memoria** |
| ![](./docs/assets/images/main-window-apps.png) | ![](./docs/assets/images/main-window.png) |

## Instalación

| Método | Cómo |
| :--- | :--- |
| **Instalador** (recomendado) | [RamSweep-Setup.exe](https://github.com/AdolfotULS/ram-sweep/releases/latest/download/RamSweep-Setup.exe). Instala RamSweep en Archivos de programa con un acceso directo en el menú Inicio; se desinstala desde Configuración de Windows. Si falta .NET Framework 4.8, lo descarga de Microsoft y lo instala antes. |
| **Portable** | [RamSweep.exe](https://github.com/AdolfotULS/ram-sweep/releases/latest/download/RamSweep.exe). Un solo archivo, nada que instalar. Ejecútalo como administrador desde cualquier carpeta. |
| Scoop | `scoop bucket add ramsweep https://github.com/AdolfotULS/ram-sweep` y luego `scoop install ramsweep/ramsweep` |
| WinGet | Aún no publicado. ID previsto: `AdolfotULS.RamSweep`. |

Las dos son la misma app y se actualizan solas. Solo se publica la última versión; Windows 7, 8 y 8.1 no son compatibles. Requiere **Windows 10 u 11** y **.NET Framework 4.8** (incluido en Windows 10 1903+ y Windows 11; en Windows 10 anteriores lo agrega el instalador, o [descárgalo de Microsoft](https://dotnet.microsoft.com/download/dotnet-framework/net48)). En su primer arranque RamSweep escribe `ramsweep-tray.exe` junto a sí misma: el proceso pequeño que mantiene el icono del área de notificación y las optimizaciones automáticas mientras la ventana está cerrada.

**¿"Windows protegió su PC"?** Las compilaciones aún no tienen firma de código, así que SmartScreen avisa en cada versión nueva hasta que tiene suficientes descargas. Para ejecutarla de forma segura:

1. Comprueba que el archivo es el publicado: su hash debe coincidir con el SHA256 que figura en "Which file do I download?" en las [notas de la versión](https://github.com/AdolfotULS/ram-sweep/releases/latest).

   ```powershell
   (Get-FileHash .\RamSweep-Setup.exe -Algorithm SHA256).Hash.ToLower()
   ```

   Si el texto es el mismo, es el mismo archivo.
2. En la ventana de SmartScreen, haz clic en **Más información** y luego en **Ejecutar de todas formas**. Windows lo pregunta una sola vez por archivo.

No desactives SmartScreen ni agregues una exclusión del antivirus para RamSweep: no hace falta.

Si instalas con Scoop, desactiva **Actualización automática** en la app para que Scoop gestione las actualizaciones. Los paquetes `winmemorycleaner` de Chocolatey, Scoop y WinGet instalan el Windows Memory Cleaner original, no RamSweep.

**¿Vienes de la 3.1 o de una versión .NET 10 (`RamSweep-SelfContained.exe`)?** Descarga la 4.0 una vez a mano: esas versiones buscan archivos que las versiones ya no publican, así que muestran un aviso que abre la última versión. Tu configuración se mantiene.

## Qué limpia

| Área de memoria | Qué hace | Windows | Server |
| :--- | :--- | :---: | :---: |
| **Combined Page List** | Vacía las páginas combinadas por la función de combinación de páginas. | 8+ | 2012+ |
| **Modified File Cache** | Escribe en disco los datos pendientes de la caché de archivos en todas las unidades fijas. | XP+ | 2003+ |
| **Modified Page List** | Escribe en disco las páginas sin guardar y las pasa a standby. | Vista+ | 2008+ |
| **Registry Cache** | Vacía las secciones del registro guardadas en memoria. | 8.1+ | 2012+ |
| **Standby List** | Borra los datos en caché de programas cerrados. Es lo que más RAM libera. | Vista+ | 2008+ |
| **Standby List (low priority)** | Borra solo las páginas en caché menos importantes. | Vista+ | 2008+ |
| **System File Cache** | Recorta la caché que Windows usa para los archivos del sistema. | XP+ | 2003+ |
| **Working Set** | Hace que los procesos en ejecución liberen la memoria que no usan. | XP+ | 2003+ |

Para comprobarlo: abre `resmon.exe` > **Memoria**, marca solo **Standby List** y pulsa **Optimizar**. Standby baja y Libre sube en la misma cantidad.

También incluye: atajo global (`CTRL+ALT+M`), icono de bandeja con colores según el uso, modo compacto, lista de procesos excluidos, inicio con Windows, siempre visible y modo de prioridad baja. La configuración se guarda en `HKEY_LOCAL_MACHINE\Software\RamSweep`.

## Comparación con la versión 3.0.8

Qué cambió en la optimización automática desde la versión 3.0.8 del proyecto original. Las optimizaciones manuales siguen ejecutando todas las áreas que elijas.

| | 3.0.8 | RamSweep |
| :--- | :---: | :---: |
| Orden de los pasos | Primero el Working Set, luego la lista standby (descarta las páginas recortadas) | Primero las cachés, el Working Set al final |
| Lista modificada, caché del registro y páginas combinadas en automático | Sí, si están elegidas | No (modo seguro, activado por defecto) |
| Lista standby en automático | Completa | Solo la de baja prioridad, salvo que la memoria esté casi llena o supere el tamaño que elijas |
| Apps en uso | Se recortan | Protegidas: primer plano, ventanas visibles, audio, últimos 2 minutos, recién abiertas y sus procesos auxiliares |
| Qué apps se recortan | Todas, cada vez | Las inactivas, de mayor a menor, con un límite de 3 s, y no otra vez antes de 10 minutos |
| Disparador | Memoria libre bajo X %, cada 5 minutos | Igual, más el aviso de poca memoria de Windows, esperas más largas tras pasadas que liberan poco y una pausa mientras las apps leen memoria del disco |
| Juegos a pantalla completa y presentaciones | Se optimiza y se notifica | Se pospone, en silencio |
| Ver qué haría | No | `/DryRun` |
| Memoria por app, estado del sistema, diagnóstico | No | Pestaña Apps, Estado del sistema, Exportar diagnóstico |

## Línea de comandos

Ejecuta como administrador.

| Comando | Efecto |
| :--- | :--- |
| `/Optimize:StandbyList,WorkingSet /Silent` | Optimiza las áreas indicadas sin abrir la ventana. |
| `/StandbyList /WorkingSet ...` | Igual, un modificador por área: `/CombinedPageList`, `/ModifiedFileCache`, `/ModifiedPageList`, `/RegistryCache`, `/StandbyList` o `/StandbyListLowPriority`, `/SystemFileCache`, `/WorkingSet`. |
| `/Install`, `/Uninstall` | Instala o quita el servicio de Windows. El `.exe` debe estar en una carpeta solo para administradores, como `C:\Program Files\RamSweep`. |
| `/DryRun`, `/DryRun:Manual` | Muestra qué haría una optimización automática (o manual) y por qué se omitiría cada app, sin cambiar nada. Se combina con `/Optimize:áreas`. |
| `/Pause[:minutos]`, `/Resume` | Pausa la optimización automática (60 minutos por defecto) o la reanuda. Funciona con RamSweep abierto o cerrado. |
| `/Reset` | Cierra ventanas bloqueadas, restablece la configuración salvo el idioma y desactiva la actualización automática. |

<details>
<summary><b>Solución de problemas y registros</b></summary>

**El antivirus o SmartScreen bloquea la app.** Necesita derechos de administrador, crea una tarea de inicio y las compilaciones no están firmadas. Para SmartScreen, sigue los pasos de [Instalación](#instalación). Si un antivirus borra o bloquea el archivo, comprueba antes su hash y luego informa el falso positivo a [Microsoft](https://www.microsoft.com/en-us/wdsi/filesubmission) o al fabricante de tu antivirus, o compílala tú mismo. Una exclusión es el último recurso: solo para el archivo exacto cuyo hash comprobaste.

**La app se cierra o no abre.** Ejecuta `RamSweep.exe /Reset` como administrador.

**Registros.** Visor de eventos (`eventvwr`) > **Registros de Windows > Aplicación**, origen **RamSweep**. Una línea de JSON por evento.

| Event ID | Significado |
| :--- | :--- |
| 1000 | Información |
| 1101 | Optimización de memoria completada |
| 1102 | Falló una o más áreas de memoria |
| 2000 | Advertencia |
| 3000 | Error |

Herramientas complementarias: [RAMMap](https://learn.microsoft.com/es-es/sysinternals/downloads/rammap), [Process Explorer](https://learn.microsoft.com/es-es/sysinternals/downloads/process-explorer).

</details>

<a name="compilar-desde-el-código"></a>
<details>
<summary><b>Compilar desde el código</b></summary>

La ventana es WPF sobre .NET Framework 4.8 (proyectos en formato SDK, C# 14 con un compilador Roslyn fijado y los polyfills de PolySharp), MVVM, sin dependencias de terceros en tiempo de ejecución. El proceso del área de notificación y el motor de memoria son Rust (`rust/`, crates `engine` y `tray`). Requiere el .NET SDK (`dotnet build`), o Visual Studio / Build Tools con la carga de trabajo de herramientas de compilación de escritorio .NET, que incluye el .NET SDK que `msbuild` necesita para resolver `Microsoft.NET.Sdk`. El paquete de destino de .NET Framework 4.8 es opcional: los ensamblados de referencia vienen de NuGet.

```cmd
cargo build --release -p ramsweep-tray --manifest-path rust\Cargo.toml
dotnet build src\RamSweep.sln -c Release
```

Compila primero la bandeja: `RamSweep.exe` lleva dentro `rust\target\release\ramsweep-tray.exe` si existe, y sin ella funciona sin el proceso del área de notificación.

o `msbuild src\RamSweep.sln /restore /p:Configuration=Release`. No hacen falta derechos de administrador.

Tests unitarios (la categoría `Integration` modifica el equipo, así que solo se ejecuta si se pide por nombre):

```cmd
%USERPROFILE%\.nuget\packages\nunit.consolerunner\3.22.0\tools\nunit3-console.exe src\Test\bin\Release\RamSweep.Tests.dll --where "cat != Integration"
```

Regenera las capturas de `docs/assets/images` con `--where "cat == Screenshots"`.

</details>

<details>
<summary><b>Traducciones</b></summary>

Los archivos están en [`src/Resources/Localization`](/src/Resources/Localization). Parte de [English.json](/src/Resources/Localization/English.json) y escribe los textos en minúsculas; la app pone las mayúsculas.

Para probar sin recompilar: guarda el archivo como `{nombre-de-locale}.json` (UTF-8, nombre según [ss64.com/locale.html](https://ss64.com/locale.html)) junto al `.exe` y abre la app. Para incluirlo, agrégalo a `Resources\Localization` como `Embedded Resource`.

</details>

## Preguntas frecuentes

**¿Cómo libero memoria RAM en Windows 11 o 10?** Instala RamSweep (o ejecuta el portable `RamSweep.exe` como administrador) y pulsa **Optimizar**. Vacía la lista en espera, recorta el working set de las apps abiertas y vacía la caché de archivos, así esa memoria vuelve a quedar libre.

**¿Cómo vacío la memoria en espera (standby)?** Activa **Lista en espera** y pulsa **Optimizar**, o ejecuta `RamSweep.exe /Optimize`. RamSweep también puede vaciarla solo cuando la memoria libre baja de un nivel que elijas.

**¿Es un "acelerador de RAM" engañoso?** No. Cada acción es una llamada documentada a la API de Windows, el código es abierto y el Monitor de recursos muestra el resultado. Ayuda sobre todo en equipos de 8–16 GB o antes de abrir algo que consume mucha memoria.

**¿Por qué necesita derechos de administrador?** Windows solo permite estas operaciones de memoria desde un proceso elevado.

**¿RamSweep tiene relación con Windows Memory Cleaner?** Empezó como un fork y hoy es un proyecto independiente con sus propias versiones. Ver [Créditos](#créditos).

## Créditos

RamSweep se basa en [Windows Memory Cleaner](https://github.com/IgorMundstein/WinMemoryCleaner) de **Igor Mundstein** (versión 3.0.8). Hasta la 3.0.28 se publicó como WinMemoryCleaner-Reloaded.

- **Igor Mundstein**: autor original de Windows Memory Cleaner. El diseño y las funciones principales vienen del proyecto original.
- **Traductores** del proyecto original: ver la lista en el [README en inglés](README.md#credits).

## Licencia

[GPL-3.0](/LICENSE), igual que el proyecto original. El copyright del código original pertenece a su autor.

La app incluye estas fuentes e iconos, cada uno con su licencia:

- [Cascadia Mono](https://github.com/microsoft/cascadia-code): [SIL Open Font License 1.1](/src/Resources/Fonts/CascadiaMono/OFL.txt)
- [Material Symbols](https://github.com/google/material-design-icons): [Apache License 2.0](/src/Resources/Icons/LICENSE)
