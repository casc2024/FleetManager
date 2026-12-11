# STRATA Driver

Aplicación Flutter para Android e iOS conectada al módulo Dispatch de FleetManager.

## Funcionalidad

- **Jobs:** identificar el conductor una vez desde Settings y recibir automáticamente las solicitudes en estado Pendiente, con Aceptar solicitud. Jobs ya no abre Conectar trabajo. Consultar órdenes, aceptar, iniciar y completar trabajos.
- **New Ticket:** cámara o galería, OCR local, edición de datos, bruto/tara/neto, confirmación manual y coordenadas opcionales.
- **History:** tickets capturados, fotos originales y cola local con reintento o descarte explícito.
- **Timesheets:** horas reales de inicio y fin registradas por el servidor, consulta de solo lectura.
- **Settings:** administrar enlaces, sincronizar y detener el seguimiento GPS iniciado voluntariamente.
- **Notificaciones:** asignaciones dirigidas exclusivamente al conductor vinculado y confirmación de aceptación en la campana de Dispatch web (Chrome/Edge en Windows). Push Android/iOS requiere Firebase/APNs y la migración del servidor. Instrucciones en [NOTIFICATIONS.md](docs/NOTIFICATIONS.md).

Los tickets se conservan cifrados en el teléfono antes de enviarse. No se aprueban ni facturan automáticamente. Los cambios de estado requieren conexión para que las horas procedan del servidor.

## Captura y lectura de tickets

La vista previa de la foto aparece antes de esperar al OCR. El lector propone
número de ticket, material, fecha/hora y pesos bruto, tara y neto. Reconstruye
las filas de las tablas de pesos y los espacios que el OCR introduce en números
de ticket numéricos. Revisar los valores contra la foto antes de enviarlos.

En Android, confirmar la captura con **✓ / Usar foto** o la selección con
**Listo / Done** cuando el selector lo solicite. Cancelar mantiene la foto y
los valores anteriores. Los errores de OCR conservan la imagen para permitir
corrección manual.

## Arquitectura y datos

`presentation` → `features/*/*_view_model.dart` → `domain` → `data`.

MVVM, Repository e inyección de dependencias por constructor. Las pantallas no acceden directamente a PostgreSQL. La API C# existente valida y persiste en el esquema **dispatch**. La aplicación no contiene credenciales de base de datos y no crea usuarios ni roles en el esquema de seguridad.

El conductor se identifica una vez en Settings mediante el código de activación
privado generado por Dispatch, o mediante teléfono y código SMS cuando el servidor
tenga ese servicio configurado. Después recibe únicamente sus trabajos liberados
con **SEND**. Asignar o editar internamente no envía la solicitud. Se conservan
los enlaces individuales para trabajos autorizados ya liberados. No compartir
códigos ni enlaces privados.

La versión **1.3.0+7** incorpora Sent → Accepted/Declined, Start, Pause/Resume y
Complete. La foto se registra después de iniciar el trabajo; sus datos se revisan
manualmente antes de enviar. Ver [reglas y despliegue](../docs/TERVOX_BUSINESS_RULES_DEPLOYMENT.md).

En el dispositivo, SQLite guarda registros cifrados con AES-256-GCM; la clave y los enlaces se guardan en Keychain/almacenamiento seguro de Android. Las solicitudes usan HTTPS, validación normal de certificados y no siguen redirecciones. No se registran tokens en consola. El OCR se realiza en el teléfono y sus propuestas deben verificarse con la imagen.

Cada ticket pendiente lleva un `clientSubmissionId` estable. La API reconoce reintentos del mismo envío y rechaza reutilizar ese ID con datos distintos. Esta información se guarda en `dispatch.ticket.review_data`; no requiere otra tabla ni otro esquema. Desplegar también los cambios C# de esta entrega antes de habilitar la sincronización móvil.

## Abrir y ejecutar

1. Abrir esta carpeta en VS Code e instalar las extensiones recomendadas Flutter y Dart.
2. Instalar Flutter 3.50 o superior (validado con Flutter 3.50.2 y Dart 3.14.2) y ejecutar `flutter doctor`.
3. Instalar Android Studio/Android SDK actualizado y configurar un emulador o teléfono con depuración USB.
4. En esta carpeta:

```powershell
flutter pub get
flutter analyze
flutter test
flutter run
```

En este equipo también se puede usar `./tool/flutter.ps1 run`: se dejó un SDK
oficial verificado en `../work/flutter-toolchain/full/flutter`, sin modificar
el PATH global. VS Code está configurado para usarlo. Si se mueve el proyecto
a otro equipo, actualizar `dart.flutterSdkPath` en `.vscode/settings.json`
o eliminar esa preferencia para usar la instalación del nuevo equipo.

La API debe estar accesible desde el teléfono mediante HTTPS válido. `localhost` del teléfono no apunta al PC. Solo para desarrollo con emulador Android existe el indicador `--dart-define=ALLOW_INSECURE_LOCALHOST=true`, limitado por el código a modo debug y direcciones locales; no usarlo en producción.

## Android e iOS

Android requiere un SDK reciente compatible con los complementos, permisos de ubicación y servicio de ubicación visible. El GPS se inicia desde el trabajo con autorización del conductor. El sistema operativo puede detenerlo si se fuerza el cierre; no se promete seguimiento después de cerrar forzosamente la aplicación.

Para compilar y publicar **iOS se necesita macOS, Xcode y firma de Apple**. Se requieren descripciones de permisos de cámara, fotos y ubicación y el modo de ubicación en segundo plano. El funcionamiento de cámara, OCR, almacenamiento seguro y GPS debe probarse en teléfonos Android/iPhone reales antes del piloto. No hay APK/IPA de producción ni firma de distribución incluidos.

## Compilación Kotlin en Windows

Si el proyecto está en `D:` y la caché de Pub está en `C:`, Kotlin puede fallar
al cerrar sus cachés incrementales (`Could not close incremental caches`).
`android/gradle.properties` configura `kotlin.incremental=false` para evitar
este problema. Las compilaciones de Kotlin pueden tardar más al recompilar.
Los avisos de Java sobre `source/target value 8` procedentes de complementos
son advertencias distintas de este fallo.

## Validación del piloto

Versión 1.0.2 (build 3): el formulario de captura conserva la misma instancia
durante toda su navegación. Volver de cámara/galería o sincronizar en segundo
plano puede reconstruir la ruta; antes esto creaba un modelo vacío y la foto
quedaba en el modelo anterior. Las pruebas de regresión recorren Jobs → New
Ticket y reconstruyen la ruta antes y después de recibir la imagen, verificando
que se conservan la foto y los campos extraídos. La prueba de integración también
usa esta navegación completa y el OCR nativo de Android.

Validación de esta corrección: 19 pruebas unitarias/interfaz y análisis estático
sin incidencias; integración Android con selector real de galería (número,
material, pesos, fecha y hora) y cámara (foto conservada al regresar). Ejecutada
en emulador Android API 37; requiere confirmar en el Samsung Android 13 reportado.
El lector admite `Time 0ut` cuando ML Kit confunde la letra O de la etiqueta.

1. Conectar un enlace válido; comprobar que no se muestran tarifas ni notas internas.
2. Aceptar e iniciar; comprobar las horas en Dispatch.
3. Fotografiar un ticket, corregir OCR y confirmar. En modo avión debe quedar pendiente después de reiniciar la app.
4. Recuperar conexión; verificar una sola captura incluso tras un reintento. Debe quedar pendiente de aprobación.
5. Activar GPS y verificar puntos del trabajo en Dispatch, pantalla bloqueada y ahorro de batería; detenerlo y comprobar que cesan.
6. Verificar rechazo de enlaces revocados y aislamiento entre trabajos.

No eliminar la aplicación ni sus datos mientras existan envíos pendientes. La pérdida del teléfono o de su clave puede impedir recuperar los registros locales.
