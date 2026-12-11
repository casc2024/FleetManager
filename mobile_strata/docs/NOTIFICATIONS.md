# Asignaciones y notificaciones de STRATA Driver 1.3.0

## Flujo implementado

1. En la web de Dispatch, seleccionar **Vincular app** en el conductor correcto.
2. Entregar el enlace privado únicamente a ese conductor. Expira a los 15 minutos,
   se utiliza una sola vez y no se consume por abrirlo en un navegador.
3. En Android/iOS, abrir **Settings → Identificar conductor** y utilizar una sola
   vez el código/enlace de activación. Jobs abre directamente, sin formulario de
   conectar órdenes ni botón «+». La app muestra el nombre y el servidor del
   conductor, y confirma si la vinculación sigue siendo válida.
4. Cada trabajo liberado con SEND aparece en **Jobs → Pendiente**, antes de los trabajos
   en progreso, con **Aceptar solicitud**. No se introducen enlaces por orden.
5. Activar **Settings → Notificaciones** y conceder permiso al teléfono.
6. Al pulsar **SEND** para una asignación válida desde la web, PostgreSQL registra un evento dirigido al
   `id_driver` asignado. El servidor entrega el aviso exclusivamente a los dispositivos
   activos vinculados a ese mismo conductor. No hay un canal global de conductores.
7. Al tocar el aviso, la app consulta sus asignaciones con la credencial privada del
   dispositivo y abre el trabajo. El payload push no contiene enlaces privados.
8. Al pulsar **Aceptar solicitud**, el servidor actualiza el estado y crea en la misma
   transacción la notificación web: **«[Conductor] aceptó el trabajo [Orden]»**.
9. La campana de la web muestra el aviso al usuario que creó la asignación; los
   administradores pueden consultar todas las aceptaciones del módulo. El estado
   leído se conserva por usuario. Reintentar la misma aceptación no genera duplicados.

Los enlaces antiguos de un solo trabajo siguen funcionando, pero para recibir
nuevas asignaciones automáticamente es necesario vincular el conductor. La
vinculación pertenece al esquema `dispatch` y no crea usuarios del esquema de
seguridad.

## Base de datos y servidor

Aplicar en este orden, después de las migraciones existentes de Dispatch:

```text
db/dispatch_mobile_notifications.sql
db/dispatch_assignment_notifications.sql
db/dispatch_business_rules_v1.sql
```

La nueva migración es repetible. Crea tablas de vinculación, dispositivos, eventos,
entregas y notificaciones web; instala un trigger en `dispatch.job`. El trigger
registra la liberación con SEND y la aceptación dentro de la transacción del cambio. No
modifica los datos históricos de proyectos, tickets ni otros esquemas.

El servidor utiliza una cola duradera de entregas por evento/dispositivo. Revisa
las asignaciones cada 15 segundos, comprueba nuevamente el conductor, estado del
trabajo, orden y dispositivo, y reintenta los fallos con espera creciente. No envía
asignaciones canceladas ni ya aceptadas. Los identificadores Firebase inválidos
se desactivan. La aceptación de un mensaje por FCM no acredita su lectura ni
su entrega al teléfono; el ID del evento y el tag/collapse reducen duplicados
si el proceso se interrumpe inmediatamente después del envío.

Los enlaces de vinculación y las credenciales del dispositivo se almacenan como
hashes en PostgreSQL. La credencial del móvil se conserva en el almacén cifrado y
se envía mediante Authorization Bearer por HTTPS, nunca en el payload push.
Desvincular el conductor revoca el acceso a nuevas asignaciones y a sus avisos;
se exige resolver los envíos pendientes antes de hacerlo. Si el servidor confirma
que la credencial antigua no existe (401/403), se permite limpiarla para reactivar
el conductor; una falla de conexión no borra la vinculación. Los enlaces privados
individuales mantienen su modelo de autorización existente.

Recompilar y desplegar/reiniciar FleetManager para habilitar las nuevas rutas.
Las migraciones faltaban en la base remota configurada que contiene ORD-000009.
Durante la corrección se aplicaron allí y se recuperaron sus asignaciones pendientes
sin modificar órdenes. El evento de ORD-000009 quedó registrado. Las consultas de
vinculación no encontraron dispositivos activos en esa base. La URL de Railway
responde a las rutas de vinculación y salud; para consultar el feed del conductor
se requiere su credencial privada.

## Firebase y Android/iOS

La entrega con la aplicación cerrada necesita Firebase Cloud Messaging y, en iOS,
Apple Push Notification service. El proyecto Firebase todavía está pendiente de
crear/configurar. Sin esa configuración la app puede cargar sus asignaciones y
mostrar las solicitudes y avisos locales mientras está activa. La consulta ocurre
cada 30 segundos o al actualizar; la versión 1.2.1 no suprime estos avisos por el
solo hecho de tener Firebase configurado. Consulta y push usan el mismo ID para
evitar duplicados. No se prometen avisos con la app cerrada sin Firebase/APNs.

1. Crear el proyecto en https://console.firebase.google.com/.
2. Registrar Android con **com.strata.strata_driver** e iOS con
   **com.strata.strataDriver**.
3. Copiar los ejemplos de `mobile_strata/config` a los respectivos archivos
   `firebase.android.local.json` y `firebase.ios.local.json`. Completar Project ID,
   App ID, API key, Messaging Sender ID y Bundle ID de iOS. Son identificadores
   de aplicación: no incorporar una clave privada de cuenta de servicio al APK/IPA.
4. Configurar el entorno del servidor:

```text
DispatchPush__Enabled=true
DispatchPush__ProjectId=<mismo proyecto Firebase del móvil>
GOOGLE_APPLICATION_CREDENTIALS=<archivo privado montado en el servidor>
```

Usar Application Default Credentials/Workload Identity cuando el hosting lo
permita y otorgar permiso para enviar mensajes FCM. Nunca subir la clave privada
al repositorio. Los datos operativos continúan en PostgreSQL.

Compilar Android con:

```powershell
flutter build apk --debug --dart-define-from-file=config/firebase.android.local.json
```

En el Mac/iOS:

1. Habilitar Push Notifications para el App ID en Apple Developer.
2. Crear/subir la clave APNs `.p8` a Firebase con Key ID y Team ID.
3. Seleccionar el equipo de firma en Xcode y actualizar perfiles. El proyecto declara
   Push Notifications, Remote notifications y Background fetch, con APNs de
   desarrollo para Debug y producción para Release/Profile.
4. Ejecutar:

```sh
flutter run -d <iphone> --dart-define-from-file=config/firebase.ios.local.json
flutter test integration_test/notifications_ios_test.dart -d <iphone>
```

La app espera el registro APNs antes de registrar la instalación con Firebase.
Si Apple no entrega el registro, Settings muestra un error específico de conexión,
firma o capacidad Push. La app no pide permiso hasta que el conductor lo activa.
La prueba de integración iOS comprueba notificaciones locales; el envío push real
requiere la configuración anterior y un mensaje desde Dispatch. No se ha compilado
ni probado físicamente iOS desde Windows.

## Windows: web en Chrome y Edge

La web incluye una campana, contador de no leídas y avisos de aceptación. La conexión
de cambios del módulo dispara la actualización; además consulta cada 5 segundos.
**Activar avisos de Windows** solicita el permiso del navegador y permite avisos del
sistema mientras Dispatch permanece abierto, incluso en otra pestaña. Utilizar
HTTPS (localhost se permite para desarrollo). Cerrar la página detiene este mecanismo;
las notificaciones permanecen guardadas y vuelven a aparecer al abrir Dispatch.
No se utiliza FCM web ni se crea una aplicación Windows de escritorio.

## Validación

Resultado: 35 pruebas móviles verificadas (incluida la interfaz de asignación y
aceptación), 39 comprobaciones del servidor/PostgreSQL y pruebas de navegador en
Chrome y Edge. Análisis Flutter sin incidencias y servidor compilado sin errores.
APK Android 1.2.1 generado e instalado en emulador.

- Pruebas PostgreSQL con dos conductores y dispositivos Android/iOS: destino
  exclusivo, aislamiento de consultas, vinculación de un solo uso y caducidad,
  aceptación transaccional, lectura por usuario, reintento y revocación.
- Pruebas Flutter del alta previa a la asignación, recepción/consulta de trabajos,
  rechazo de un push de otro dispositivo, deduplicación y avisos locales sin Firebase.
- Pruebas automatizadas de la interfaz en Chrome y Edge instalados en Windows:
  campana, permiso del navegador, generación del aviso, marcado leído, contenido
  seguro y diálogo de vinculación. Los endpoints y el constructor de notificación
  del sistema están simulados en esta prueba de navegador.
- Compilación Android y análisis estático de Flutter. Las pruebas de servidor
  inyectan un emisor FCM simulado; no se han enviado mensajes reales a teléfonos.
- La suite C# histórica InventoryChecks conserva fallos preexistentes relacionados
  con `MaterialIqDataSource`; el flujo de notificaciones tiene un proyecto aislado:
  `tests/DispatchNotificationsChecks.csproj`.

La activación final requiere aplicar la migración, desplegar el servidor,
configurar Firebase/APNs y comprobar con dos teléfonos reales que solo el
conductor asignado recibe el aviso, acepta y actualiza la campana web.

## Actualizar la app instalada

El despliegue web de Railway no actualiza el binario del iPhone. Recompilar la
versión **1.2.1 (build 6)** con el flujo iOS correspondiente de Codemagic/Mac y
actualizar la instalación del teléfono. Si muestra una identidad antigua no
verificada, desvincularla desde Settings (sin envíos pendientes) y activar el
conductor correcto una sola vez. No se ha generado un IPA ni ejecutado una
compilación iOS desde Windows.
