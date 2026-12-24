# Transferencia de fotos

App de Windows para pasar fotos y videos del teléfono a la computadora. Funciona con **Android** e **iPhone**, de dos maneras:

- **Por cable USB:** ves las carpetas del teléfono, elegís qué copiar (o mover) y la app lo pasa a la carpeta que quieras, sin pisar nada y verificando cada archivo.
- **Por Wi‑Fi (ideal para iPhone):** la computadora muestra un código QR, lo escaneás con el iPhone y mandás las fotos desde Safari. No hace falta cable ni instalar nada en el iPhone.

## Descargar el ejecutable

En GitHub, entrá a la pestaña **Actions**, abrí la última ejecución de «Compilar ejecutable» que terminó bien y bajá, al final de la página, uno de estos archivos:

- **Transferencia-portable:** un único `Transferencia.exe`. Lo abrís con doble clic, sin instalar.
- **Transferencia-instalador:** un instalador que agrega la app al menú Inicio y, si querés, al escritorio. No pide permisos de administrador.

Cuando se publique una versión con etiqueta (por ejemplo `v1.1.0`), los dos archivos también quedan en la sección **Releases** del repositorio.

> La primera vez, Windows puede mostrar «Windows protegió su PC» porque el programa no está firmado. Tocá «Más información» y después «Ejecutar de todas formas».

**Requisitos:** Windows 10 u 11 de 64 bits y el componente «Microsoft Edge WebView2 Runtime» (Windows 11 ya lo trae; en Windows 10 la app avisa si falta).

## Usarla con un iPhone

### Opción 1: por Wi‑Fi (recomendada)

1. Abrí la app en la computadora y tocá **Recibir por Wi‑Fi** en el menú de la izquierda (o el botón «¿Sin cable o el iPhone no aparece?»).
2. Si Windows pregunta si permitís el acceso a la red, elegí **Permitir** en redes privadas.
3. Con el iPhone conectado a la **misma red Wi‑Fi**, abrí la Cámara y apuntá al código QR. También podés escribir en Safari la dirección que aparece debajo del código.
4. En el iPhone tocá **Elegir fotos y videos**, marcá las que quieras y tocá **Agregar**.
5. Dejá la página abierta y el iPhone desbloqueado hasta que diga «¡Listo!». Las fotos quedan en `Recibidas por Wi-Fi`, dentro de la carpeta de destino.

Detalles útiles:

- Si se corta (por ejemplo, se bloqueó la pantalla), volvé a elegir las mismas fotos: las que ya llegaron se omiten.
- Solo puede mandar archivos quien tenga la dirección completa: lleva una clave que cambia cada vez que activás la recepción.
- Si el iPhone no abre la página, revisá que la computadora y el iPhone estén en la misma red y que no sea una red de invitados (esas suelen aislar los equipos). Si aparecen varias direcciones, probá con la otra.
- Para apagar la recepción, tocá **Dejar de recibir**.

### Opción 2: por cable

1. Conectá el iPhone con el cable, desbloquealo y tocá **Confiar** cuando pregunte «¿Confiar en esta computadora?».
2. Si Windows no lo reconoce, instalá **Dispositivos Apple** (Apple Devices) desde Microsoft Store.
3. Recomendado: en el iPhone, en **Ajustes › Fotos › Transferir a Mac o PC**, elegí **Mantener originales**. Así se evitan errores de copia.
4. Las fotos que están solo en iCloud no aparecen por cable: descargalas antes al iPhone o usá la opción por Wi‑Fi.

### Fotos HEIC

El iPhone guarda las fotos en formato HEIC, que Windows no siempre puede abrir. Con la opción **Guardar también en JPG las fotos HEIC** (activada de fábrica), la app guarda el HEIC original y además una copia `.jpg` al lado. Funciona tanto por cable como por Wi‑Fi. Por Wi‑Fi, el iPhone normalmente ya manda las fotos convertidas a JPG.

## Usarla con Android

1. Conectá el teléfono con un cable USB de datos y desbloquealo.
2. Tocá la notificación «Cargando por USB» y elegí **Transferencia de archivos** (a veces dice «MTP»).
3. En la app, elegí carpetas o fotos, tocá **Copiar** o **Cortar** y después **Pegar en destino**.

La opción por Wi‑Fi también funciona desde el navegador de Android.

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
