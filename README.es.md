# Tangerpop

[English](README.md)

Diccionario de chino para Windows que reconoce la palabra bajo el cursor, en texto o en
imágenes, y muestra su pinyin y su significado en un popup. Todo se procesa en el equipo; solo se
conecta a internet para descargar los diccionarios que elijas ([privacidad](PRIVACY.md), en inglés).

Es una versión beta. Lo más fácil es instalarla desde la [Microsoft Store](https://apps.microsoft.com/detail/9nfwp971n70h),
sin advertencias de Windows y con actualizaciones automáticas. También hay un instalador en
[Releases](https://github.com/EdgarConD/tangerpop/releases), que recibe antes las versiones nuevas. Lo que sigue también
explica cómo compilarla.

El proyecto, sus carpetas y sus archivos conservan el nombre original, ChineseView.

## Requisitos para compilar

- Windows 10 (versión 2004 o posterior) u 11, de 64 bits
- .NET 10 SDK
- Visual Studio 2026 o una versión compatible con .NET 10

## Cómo probarlo

1. Abre `ChineseView.slnx` en Visual Studio y ejecútalo con `Ctrl + F5`.
2. Coloca el cursor sobre texto chino en otra aplicación.
3. Presiona `Ctrl + Shift + D`.

| Atajo | Acción |
|---|---|
| `Ctrl + Shift + D` | Consultar la palabra bajo el cursor o cerrar el popup |
| `Ctrl + Shift + O` | Leer texto de una imagen |
| `Ctrl + Shift + E` | Buscar una palabra |
| `Ctrl + Shift + A` | Escuchar la última palabra |
| `Ctrl + Shift + S` | Configuración |
| `Ctrl + Shift + Q` | Salir |

Se cambian en **Configuración → Atajos**. Las letras y los números necesitan dos de Ctrl, Alt y Shift, para no quitar a
otras aplicaciones los suyos, como `Ctrl + C`. Si otra aplicación ocupa un atajo, los demás siguen funcionando y
Configuración indica cuál falta.

Al abrirlo aparece su ventana. **Inicio** tiene el buscador, tus palabras guardadas, cuántas palabras nuevas llevas en los
últimos siete días y el botón grande que pausa Tangerpop. Al lado están **Palabras**, la **Guía**, con una oración para
probar y un recorrido que explica la ventana paso a paso, y **Configuración**. Cerrar la ventana no cierra Tangerpop, que
sigue junto al reloj: un clic en su icono la vuelve a abrir. Si Windows lo inicia, solo muestra un aviso que desaparece
solo. El menú del icono permite abrir la ventana, pausar, marcar el texto chino de la pantalla, consultar al detener el
cursor, ir a la configuración y salir.

## Consultar una palabra

La palabra identificada se marca en la pantalla, sobre el texto original, y el popup
aparece debajo sin taparla. Si la aplicación no informa dónde está cada carácter, el popup
muestra un fragmento de la oración con la palabra resaltada.

El popup muestra la palabra, el pinyin y los primeros significados. A la derecha del título
están el altavoz (si Windows tiene una voz china), los **ejemplos**, la estrella para **guardar** la
palabra y `⋯`, que abre el resto. Los ejemplos y `⋯` recuerdan si los dejaste abiertos.

El botón de ejemplos solo aparece en las palabras que los tienen. Muestra hasta tres oraciones
de Tatoeba y el nombre de sus autores. La traducción es al español si la interfaz está en español y
existe; en los demás casos, al inglés.
Con la interfaz en otro idioma solo salen las traducidas al inglés, que son menos.

En `⋯` están:

- **Caracteres**: pinyin y significado de cada Hanzi. Un clic abre su ficha y la flecha
  vuelve a la palabra anterior.
- **Fijar**: mantiene el popup abierto aunque muevas el cursor. `Ctrl + Shift + D` lo cierra.
- **Copiar**: la palabra sola.
- **Trazos**: animación del orden de los trazos.
- **Otras acciones…** abre **Copiar ficha**, con pinyin y definiciones; **Leer imagen**, igual que
  `Ctrl + Shift + O`, y **Ajustar**, para elegir otra coincidencia del diccionario o mover los extremos de la palabra,
  por ejemplo de `朋友` a `女朋友`, sin volver a leer la pantalla.

La oración se separa en sus palabras más probables según la frecuencia de uso de cada una:
en `他从马上下来` se obtiene `马上` o `下来`, no `上下`. Los significados de uso común
aparecen antes que los apellidos y otros nombres propios.

Mientras el popup está abierto, `Esc` lo cierra, `1` escucha, `2` guarda la palabra y `3` muestra los ejemplos. Esas
teclas vuelven a su aplicación en cuanto escribes otra, a los 15 segundos y siempre que una aplicación ocupa toda la pantalla. Si el popup
apareció solo, los números esperan a que el cursor esté dentro. Se apagan en **Configuración → Atajos**.

Con `Ctrl + Shift + D` sobre texto inglés se hace la búsqueda inversa en las definiciones de CC-CEDICT, con
expresiones de hasta cuatro palabras: `happy` puede producir `高兴`.

En **Configuración → Consulta** se puede activar la consulta al detener el cursor, sin usar
el atajo. No repite consultas en una posición inmóvil ni muestra avisos cuando no encuentra
nada, solo responde a texto chino, y se suspende con el popup fijado o con un botón del ratón o un modificador presionado.

## Buscar una palabra

El buscador de **Inicio**, que también se abre con `Ctrl + Shift + E`, es para lo que no está en la pantalla. Acepta:

- Hanzi, en cualquiera de las dos escrituras. Una frase entera se separa en sus palabras.
- Pinyin sin tonos (`pengyou`), con números (`peng2 you`) o con marcas (`péngyou`). `v` vale por `ü`, y el apóstrofo
  separa sílabas: `xi'an` no es `xian`.
- Inglés. Lo que puede ser las dos cosas, como `women`, se busca de las dos formas.

Las flechas eligen un resultado y `Enter`, o un clic, abre su popup al lado.

## Mis palabras

La sección **Palabras** tiene la lista de lo que has consultado, de lo más reciente a lo más
antiguo, con el pinyin, el significado, el nivel HSK, la frecuencia de uso, cuántas veces consultaste
cada palabra y la oración donde estaba. Se puede buscar por Hanzi, pinyin sin tonos o significado,
filtrar por nivel y ordenar. **Guardadas** reúne las que marcaste con la estrella.

- La oración es la completa, aunque ocupe varias líneas. Una palabra guardada conserva la oración con
  la que se guardó; las demás, la última.
- Volver a la misma palabra antes de un minuto no cuenta como otra consulta.
- En `⋯` se pausa el historial o se borra. Borrarlo conserva las guardadas; `Supr` borra las
  seleccionadas.
- La lista solo existe en este equipo, en `%LocalAppData%\ChineseView\words.sqlite3`.

### Mazos

En **Guardadas**, **+ Nuevo mazo** crea un mazo con el nombre que escribas. La carpeta junto a cada
palabra la mueve a un mazo; si hay varias seleccionadas, las mueve todas. Cada palabra está en un solo
mazo. Para cambiar el nombre de un mazo o borrarlo, usa `⋯` con el mazo abierto o el botón derecho sobre
su nombre. Al borrarlo, sus palabras siguen guardadas.

### Llevarlas a Anki

Pulsa **Enviar a Anki** y elige o escribe el mazo: van las palabras seleccionadas o, si no hay, todas
las que muestra la lista. Tus mazos llegan dentro de ese: las palabras de «Viajes» van a
`Chino::Viajes`. Cada tarjeta lleva delante la palabra y su oración, y
detrás el pinyin, los significados y el nivel, que también va como etiqueta.

- Con Anki instalado se abre su ventana para importar. Si además está abierto y tiene el complemento
  [AnkiConnect](https://ankiweb.net/shared/info/2055492159), las palabras entran sin preguntar y se
  puede elegir entre los mazos que ya existen.
- Sin Anki en este equipo, **Exportar** crea un `.apkg` que se abre en Anki en otro ordenador o en
  el móvil.
- Anki reconoce las palabras que ya tiene: no las repite ni cambia lo que hayas editado en ellas.
- Si mueves a otro mazo una palabra que ya está en Anki, su tarjeta se mueve al volver a enviarla. Eso
  necesita AnkiConnect; sin él, la tarjeta se queda donde estaba.

## Texto chino en pantalla

Cuando la pantalla está quieta, Tangerpop lee el monitor del cursor y subraya el texto
chino, también dentro de imágenes y videos en pausa. Los clics llegan con normalidad a la
aplicación de abajo.

- Para seleccionar texto, mantén `Ctrl` y arrastra sobre él. Sin soltar `Ctrl`, `C` lo copia.
- **Qué marcar** permite dejar solo tus palabras guardadas, o también las que están por encima de tu nivel HSK. Sin
  la marca, una palabra se sigue pudiendo consultar.
- Se activa o desactiva en **Configuración → Consulta** o en el menú de la bandeja; pausar
  Tangerpop también lo detiene.
- Con el **modo juego**, no hay marcas ni consultas automáticas mientras una aplicación ocupa
  toda la pantalla. En las **aplicaciones excluidas** no las hay nunca. En ambos casos los
  atajos siguen funcionando. De fábrica, el modo está apagado y no hay exclusiones.

La pantalla se compara varias veces por segundo en bloques de 32 × 32 píxeles, y cada vez menos cuanto
más tiempo lleva quieta: a los cinco minutos, cada tres segundos, salvo que uses el ratón o el teclado. Cuando unos
bloques cambian, sus marcas desaparecen; cuando vuelven a estar quietos, el OCR lee solo esa
zona. El modelo de OCR sale de la memoria a los pocos segundos y vuelve cuando hace falta.
Lo demás se conserva, y una animación en otra parte no lo afecta. Las marcas no salen en
las capturas de pantalla, y las ventanas de Tangerpop no se leen a sí mismas.

## Imágenes y videos

Cuando una aplicación no expone su texto, Tangerpop captura la zona del cursor y la lee
con un OCR local. Las calidades equilibrada y precisa usan PP-OCRv6 (la precisa amplía más
la imagen) y recurren al OCR de Windows si no encuentran texto; la rápida usa el de Windows.

Si hay texto cerca pero no bajo el cursor, o al presionar `Ctrl + Shift + O`, se abre una
captura fija de la pantalla: un clic consulta una palabra, un arrastre marca texto para
copiarlo con `Ctrl + C` o consultarlo, `Tab` oculta los controles y `Esc` sale. Las capturas
solo existen en memoria y nada se envía a internet.

## Configuración

Está repartida en páginas: General, Consulta, Apariencia, Definiciones, Audio y Atajos. Cada cambio se aplica y se
guarda al momento. En
**Apariencia**, la vista previa usa el popup real y cambia al instante. Se puede elegir la fuente china
entre las instaladas en Windows, su tamaño, la escritura simplificada, la tradicional o ambas y cuál va primero, el
formato del pinyin y si va encima de cada carácter, el color de la palabra (tono, nivel HSK 3.0 o frecuencia), el tema, el
acento, el ancho, la opacidad y la voz. Con un tema de contraste de Windows, todas las ventanas usan sus colores. Las opciones de lectura de imágenes están en
**Consulta → Avanzado**. Las preferencias se guardan en `%LocalAppData%\ChineseView\settings.json`.

Si Windows no tiene una voz china, **Audio** muestra un botón que abre su página para añadirla. Al volver, Tangerpop la
encuentra sola.

En el primer inicio, CC-CEDICT se importa a una base SQLite local en
`%LocalAppData%\ChineseView\dictionary.sqlite3`; mientras tanto hay un vocabulario reducido.
Las fuentes y sus licencias están en [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md).

**General → Enviar comentarios** abre un formulario de GitHub en el navegador; la aplicación no envía nada.
**General → Apoyar el proyecto** abre la página de donaciones. Las dos direcciones están en `AppInfo.cs`.
**General → Acerca de Tangerpop** dice la versión y abre los avisos de terceros.

## Bienvenida

En el primer inicio, cuatro pasos preguntan el idioma, el tipo de chino (la escritura elegida aparece
primero en el popup), si cada tono lleva su color y los diccionarios, y enseñan los atajos con una frase de prueba. El
último también pregunta si pronunciar cada palabra, y ayuda a instalar una voz china si falta. Las descargas siguen
mientras tanto. Al terminar, un recorrido explica la ventana principal; se repite con **Guía**. La bienvenida se vuelve a
abrir en **Configuración → Guía de bienvenida**.

## Idiomas de la interfaz

La interfaz sigue el idioma de Windows y usa inglés si no está disponible. Se puede elegir otro
en el primer inicio o en **Configuración → Idioma**. Las definiciones son aparte: dependen de los
[diccionarios](#diccionarios-en-otros-idiomas) instalados.

| Idioma | Definiciones | Traducción de la interfaz |
|---|---|---|
| Español | En inglés | Original |
| English | Incluidas | Pendiente de revisión por un hablante nativo |
| Tiếng Việt | Descarga opcional | Pendiente de revisión por un hablante nativo |
| ไทย | En inglés | Pendiente de revisión por un hablante nativo |
| 한국어 | En inglés | Pendiente de revisión por un hablante nativo |

Cada idioma es un archivo de unos 12 KB en `Languages`. Para añadir uno:

1. Copia `Languages/en.json` con el código del idioma, por ejemplo `fr.json` o `pt-BR.json`.
2. Escribe su nombre en `language.name` y traduce los demás valores. Conserva las claves y las
   marcas como `{0}`, que se sustituyen por un dato; `{app}`, que es el nombre de la aplicación, y `{Analyze}` y otras parecidas,
   que son las teclas de cada atajo.
3. Ejecuta las comprobaciones funcionales, que avisan si falta un texto o una marca.

No hace falta cambiar el código. Un texto que falte se muestra en inglés.

## Diccionarios en otros idiomas

CC-CEDICT, en inglés, está incluido. El primer inicio ofrece descargar otros, varios a la vez y con
el espacio que ocupa cada uno; se puede omitir. En **Configuración → Definiciones** se descargan o
eliminan después.

| Idioma | Diccionario | Palabras | Descarga | En disco |
|---|---|---|---|---|
| Alemán | HanDeDict | 161.371 | 11 MB | 21 MB |
| Francés | CFDICT | 56.296 | 4 MB | 6 MB |
| Indonesio | CC-CIDICT | 125.683 | 10 MB | 16 MB |
| Vietnamita | CVDICT, traducido en su mayor parte con IA | 122.597 | 4 MB | 20 MB |

CC-CEDICT sigue decidiendo qué caracteres forman una palabra. El popup muestra las definiciones de los
diccionarios instalados, primero la del idioma de la interfaz, y usa el inglés en las pronunciaciones que ninguno tiene.
La búsqueda inversa sigue siendo solo desde el inglés.

Cada archivo viene del sitio de sus autores por HTTPS y se convierte en una base SQLite en
`%LocalAppData%\ChineseView\dictionaries`. Los de alemán, francés y vietnamita son una versión fija y se
comprueba su SHA-256. El indonesio no ofrece una dirección por versión, así que solo se comprueba que
el archivo sea un diccionario con el tamaño esperado. Si una comprobación falla, el archivo se descarta.

Para añadir otro diccionario en formato CEDICT basta una entrada en `Data/dictionaries.json`.

## Limitaciones actuales

- El OCR puede equivocarse con manuscrito, letra muy pequeña, fuentes decorativas o fondos
  complejos. El popup avisa cuando la lectura es dudosa.
- En imágenes, la posición de cada carácter dentro de su línea es una estimación, por lo que
  la marca puede desviarse un poco.
- El contenido protegido por DRM y los juegos en pantalla completa exclusiva pueden producir
  una captura negra.
- La separación de palabras usa el diccionario y la frecuencia, no el sentido de la oración,
  por lo que algunas frases ambiguas (`乒乓球拍卖完了`) pueden dividirse mal.
- No hay un diccionario libre y actual en español, tailandés o coreano; con esos idiomas las
  definiciones siguen en inglés.
- Un mazo exportado no incluye audio ni imágenes. Si una palabra ya está en Anki, enviarla otra vez no
  actualiza su oración.

## Instalador

`installer/build.ps1` crea `publish/Tangerpop-<versión>-setup.exe`, de unos 100 MB. Incluye .NET, así que no hay que
instalar nada antes, y se instala solo para el usuario, sin permisos de administrador. La versión es la de
`ChineseView.csproj`. Con `-Store` crea el paquete de la Microsoft Store. Al desinstalar pregunta si se borran también las palabras guardadas y la configuración.

## Comprobaciones funcionales

`dotnet run --project Tests/ChineseView.FunctionalTests.csproj` comprueba selección léxica,
límites Unicode, espera del cursor, preferencias y geometría de selección OCR.
`--live` comprueba la lectura de la pantalla quieta y mide su consumo durante medio minuto.
Añade `-- --ui --ocr` para comprobar también el popup y la configuración, y ejecutar el OCR
sobre imágenes sintéticas. `--screen` lee además una ventana real, que aparece un
momento en pantalla, y `--render <carpeta>` guarda imágenes de la interfaz. `--download` descarga los
diccionarios opcionales (unos 30 MB) para saber si sus enlaces siguen funcionando.

## Licencia

Copyright (C) 2026 EdgarConD. El código se distribuye bajo la [GPL-3.0](LICENSE), sin ninguna garantía. Los
diccionarios, los datos, los modelos y las librerías conservan sus propias licencias, que están en
[`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md).
