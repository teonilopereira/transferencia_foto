# Transferencia de fotos

App de Windows para pasar fotos y videos del teléfono a la computadora. Funciona con **Android** e **iPhone**:

- **Por cable USB (la forma principal):** ves las carpetas del teléfono, elegís qué copiar (o mover) y la app lo pasa a la carpeta que quieras, sin pisar nada y verificando cada archivo.
- **Por Wi‑Fi (opcional):** para cuando no tenés el cable o Windows no reconoce el iPhone. La computadora muestra un código QR, lo escaneás con el iPhone y mandás fotos y videos desde Safari. También sirve al revés: elegís fotos en la PC y las bajás al iPhone. No hace falta cable ni instalar nada en el iPhone.

## Descargar el ejecutable

En GitHub, entrá a la pestaña **Actions**, abrí la última ejecución de «Compilar ejecutable» que terminó bien y bajá, al final de la página, uno de estos archivos:

- **Transferencia-portable:** un único `Transferencia.exe`. Lo abrís con doble clic, sin instalar.
- **Transferencia-instalador:** un instalador que agrega la app al menú Inicio y, si querés, al escritorio. No pide permisos de administrador.

Cuando se publique una versión con etiqueta (por ejemplo `v1.1.0`), los dos archivos también quedan en la sección **Releases** del repositorio.

> Mientras el programa no esté firmado (ver [Firma del ejecutable](#firma-del-ejecutable)), Windows puede mostrar «Windows protegió su PC». Tocá «Más información» y después «Ejecutar de todas formas».

**Requisitos:** Windows 10 u 11 de 64 bits y el componente «Microsoft Edge WebView2 Runtime» (Windows 11 ya lo trae; en Windows 10 la app avisa si falta).

## Cómo se guardan las fotos

- **Ordenadas por fecha:** cada foto o video va a una carpeta por año y mes (por ejemplo `2026\12 diciembre`), según la fecha en que se sacó, leída del propio archivo. La fecha del archivo en Windows también queda la de la foto, no la del día en que se copió.
- **Sin duplicados:** la app recuerda lo que ya pasó a cada carpeta de destino. Si volvés a elegir las mismas fotos (desde otra carpeta del teléfono o desde «Fotos»), se omiten, aunque el iPhone informe otro tamaño. Si borraste una de la PC, se vuelve a copiar.
- **Copias JPG en paralelo:** las copias JPG de las fotos HEIC se hacen mientras sigue la copia, sin frenarla.
- Si se corta la luz o se cierra la app a mitad de una copia, la próxima vez se borran solos los archivos que quedaron a medias.

## Usarla con un iPhone

### Opción principal: por cable USB

1. Conectá el iPhone con el cable, desbloquealo y tocá **Confiar** cuando pregunte «¿Confiar en esta computadora?».
2. Si Windows no lo reconoce, instalá **Dispositivos Apple** (Apple Devices) desde Microsoft Store.
3. Recomendado: en el iPhone, en **Ajustes › Fotos › Transferir a Mac o PC**, elegí **Mantener originales**. Así se evitan errores de copia.
4. Las fotos que están solo en iCloud no aparecen por cable: descargalas antes al iPhone o usá la opción por Wi‑Fi.
5. En la app, elegí carpetas o fotos, tocá **Copiar** o **Cortar** y después **Pegar en destino**.

### Opción extra: por Wi‑Fi (sin cable)

Sirve cuando no tenés el cable a mano o Windows no reconoce el iPhone. No necesita los drivers de Apple.

1. Abrí la app en la computadora y tocá **Recibir por Wi‑Fi** en el menú de la izquierda (o el botón «¿Sin cable o el iPhone no aparece?»).
2. Si Windows pregunta si permitís el acceso a la red, elegí **Permitir** en redes privadas.
3. Con el iPhone conectado a la **misma red Wi‑Fi**, abrí la Cámara y apuntá al código QR. También podés escribir en Safari la dirección que aparece debajo del código.
4. En el iPhone tocá **Elegir fotos y videos**, marcá fotos, videos o Live Photos y tocá **Agregar**.
5. Dejá la página abierta y el iPhone desbloqueado hasta que diga «¡Listo!». Las fotos quedan en `Recibidas por Wi-Fi`, dentro de la carpeta de destino.

Detalles útiles:

- Si se corta (por ejemplo, se bloqueó la pantalla), volvé a elegir las mismas fotos: las que ya llegaron se omiten.
- **Seguridad:** cada código QR sirve para **un solo teléfono**. Cuando el iPhone lo abre, lo cambia por una clave propia y la app muestra enseguida un código nuevo (por si querés conectar otro teléfono). Aunque alguien haya visto o copiado el código usado, ya no le sirve para mandar ni bajar archivos. Con **Nuevo código** invalidás el que está en pantalla.
- **Videos y Live Photos:** los videos se mandan igual que las fotos. De una Live Photo, Safari manda la foto; para pasar también el movimiento, en Fotos abrí la Live Photo, tocá Compartir › **Guardar como video** y mandá ese video.
- Si el iPhone no abre la página, revisá que la computadora y el iPhone estén en la misma red y que no sea una red de invitados (esas suelen aislar los equipos). Si aparecen varias direcciones, probá con la otra.
- Para apagar la recepción, tocá **Dejar de recibir**.

### De la computadora al iPhone (por Wi‑Fi)

1. En **Recibir por Wi‑Fi**, tocá **Mandar al teléfono…** y elegí fotos o videos de la PC.
2. En la página que tenés abierta en el iPhone aparecen en «De la computadora al iPhone» (se actualiza sola).
3. **Fotos:** mantené apretada la foto y tocá **Agregar a Fotos**. **Videos:** tocá **Bajar**; quedan en Archivos › Descargas, y desde ahí Compartir › **Guardar video** los pasa a Fotos.

### Fotos HEIC

El iPhone guarda las fotos en formato HEIC, que Windows no siempre puede abrir. Con la opción **Guardar también en JPG las fotos HEIC** (activada de fábrica), la app guarda el HEIC original y además una copia `.jpg` al lado. Funciona tanto por cable como por Wi‑Fi. Por Wi‑Fi, el iPhone normalmente ya manda las fotos convertidas a JPG.

## Usarla con Android

1. Conectá el teléfono con un cable USB de datos y desbloquealo.
2. Tocá la notificación «Cargando por USB» y elegí **Transferencia de archivos** (a veces dice «MTP»).
3. En la app, elegí carpetas o fotos, tocá **Copiar** o **Cortar** y después **Pegar en destino**.

La opción por Wi‑Fi también funciona desde el navegador de Android.

## Firma del ejecutable

Windows muestra «Windows protegió su PC» (SmartScreen) con los programas que no están firmados digitalmente. No es un error: hasta que se firme, se abre con «Más información» › «Ejecutar de todas formas».

Para que no aparezca hace falta un **certificado de firma de código**, que tiene costo. Algunas opciones:

- **Certificado de una autoridad certificadora** (por ejemplo DigiCert, Sectigo o SSL.com), de tipo OV o EV. Con OV el aviso puede seguir apareciendo hasta que el programa junta reputación; EV lo quita antes.
- **Azure Trusted Signing** (servicio de Microsoft con suscripción mensual).
- **SignPath Foundation**, que firma gratis algunos proyectos de código abierto si cumplen sus requisitos.

El proyecto ya está preparado: si cargás el certificado en GitHub, cada compilación firma el `.exe` y el instalador solo.

1. Exportá el certificado como archivo `.pfx` con contraseña.
2. Convertilo a texto base64 (en PowerShell: `[Convert]::ToBase64String([IO.File]::ReadAllBytes("cert.pfx")) | Set-Clipboard`).
3. En GitHub, en **Settings › Secrets and variables › Actions**, creá dos secrets: `WINDOWS_CERT_PFX_BASE64` (el texto) y `WINDOWS_CERT_PASSWORD` (la contraseña).

Para firmar en tu PC: definí `SIGN_PFX_PATH` y `SIGN_PFX_PASSWORD` antes de correr `installer\build.ps1`. Sin esas variables, todo se compila igual, sin firmar.

## Compilar desde el código

Hace falta el [SDK de .NET 10](https://dotnet.microsoft.com/download).

```powershell
# Probar
dotnet test Transferencia.slnx

# Generar publish\Transferencia.exe (y el instalador en dist\ si está Inno Setup 6)
powershell -ExecutionPolicy Bypass -File installer\build.ps1
```

Para probar sin teléfono: `Transferencia.exe --fake "C:\una\carpeta\con\fotos"`.

El flujo de GitHub Actions (`.github/workflows/build.yml`) hace lo mismo en cada pull request y en `main`, y deja el `.exe` y el instalador para descargar.
