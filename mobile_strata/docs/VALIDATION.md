# Validación de STRATA Driver — actualización al 7 de diciembre de 2026

## Comprobaciones realizadas

- SDK oficial Flutter **3.50.2 / Dart 3.14.2**, archivo verificado con el SHA256 del manifiesto oficial.
- `flutter pub get`: dependencias resueltas y `pubspec.lock` generado.
- `flutter analyze --no-pub`: **sin observaciones**.
- Suite Flutter: **10 pruebas aprobadas**. Incluye enlaces seguros, lectura OCR, pesos inconsistentes, reintentos, errores permanentes, caché, cambios de estado fallidos, confirmación del ticket y navegación móvil.
- Prueba adicional del flujo móvil con fuentes reales: aprobada; vista de 390 × 844, navegación por las cuatro pestañas y apertura/validación de New Ticket.
- La imagen `new-ticket-preview.png` procede del renderizador de Flutter con datos de prueba, no de un teléfono conectado.
- API C#: compilación correcta, sin errores ni advertencias.
- PostgreSQL temporal aislado: ocho capturas simultáneas con el mismo ID devuelven un único ticket; reutilizar ese ID con otro contenido falla; otro trabajo queda aislado y se persisten exactamente dos capturas en total. Base temporal eliminada al terminar.
- Plists/XML de plataformas y referencias a recursos de OCR iOS comprobados.

## Pendiente antes de instalar en un teléfono

- El SDK Android ya está configurado y hay un emulador conectado. La compilación descargó CMake 3.22.1 utilizando las licencias existentes.
- Posteriormente se configuró Android SDK y se generó correctamente el APK debug (`flutter build apk --debug --no-pub`). Se corrigió un fallo de las cachés incrementales de Kotlin en Windows con `kotlin.incremental=false`. No se generó AAB de distribución ni IPA; iOS requiere Mac, Xcode y firma Apple.
- APK debug instalado en el emulador conservando los datos existentes. Android confirmó el inicio correcto de `com.strata.strata_driver/.MainActivity`.
- Verificar cámara, galería, OCR nativo, permisos, persistencia tras reiniciar y seguimiento con pantalla bloqueada en dispositivos Android/iPhone reales.
- Configurar el servidor HTTPS de Dispatch accesible desde el teléfono y desplegar la mejora de idempotencia de la API.
- Revisar firma de distribución, políticas de privacidad y requisitos de las tiendas antes de publicar.

## Repetir comprobaciones

### Actualización de imágenes Android — 7 de diciembre de 2026

- Versión 1.0.1+2: análisis sin observaciones y 16 pruebas unitarias/de interfaz aprobadas.
- Prueba nativa de OCR aprobada con número, fecha, hora, material, bruto, tara y neto comprobados en el formulario.

- La imagen se presenta al regresar del selector/cámara, antes de esperar al OCR.
- Los errores o tiempos de espera del OCR y los fallos de liberación del reconocedor conservan la foto y muestran una explicación.
- El parser recompone las filas de las columnas de pesos y corrige espacios introducidos por OCR en números de ticket numéricos.
- Prueba nativa en el emulador: selección del ticket desde Android Photo Picker, confirmación «Done», regreso con imagen visible y campos de ticket/neto/material poblados. Captura con la cámara del emulador, confirmación «Done» y regreso con la nueva imagen: prueba aprobada.
- La galería requiere confirmar la selección cuando Android muestra «Done/Listo» y la cámara requiere confirmar la captura. Cancelar conserva la foto y datos anteriores.
- Prueba de cámara realizada con la escena virtual del emulador. La extracción completa del ticket se comprobó con una imagen de prueba, no fotografiando un ticket físico.

### Comandos

```powershell
./tool/flutter.ps1 analyze --no-pub
./tool/flutter.ps1 test --no-pub --reporter expanded
./tool/flutter.ps1 test test/mobile_flow_test.dart --no-pub --dart-define=WRITE_PREVIEWS=true
./tool/flutter.ps1 doctor
```

El acceso sigue siendo por enlaces privados de trabajos del módulo Dispatch.
Un inicio de sesión de cuenta de conductor, notificaciones push y edición de
timesheets no forman parte de esta primera implementación.
