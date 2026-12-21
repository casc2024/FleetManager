# TERVOX website — ASP.NET Core 9

Sitio público independiente, migrado desde `TERVOX_Industrial_v14`. Conserva la landing y la página de precios. El formulario se procesa en C# y permite enviar con el correo profesional de GoDaddy mediante SMTP; no necesita PHP ni base de datos. Resend sigue disponible como proveedor opcional explícito.

## Ejecutar localmente

Instala el SDK de .NET 9. Desde `D:\demo\FleetManager\website`:

```powershell
dotnet run
```

Abre http://localhost:5099. No abras el HTML directamente para probar el formulario.

## Configurar correo

Configura estas variables en el servicio que aloje **este sitio**:

| Variable | Valor |
| --- | --- |
| `EMAIL_PROVIDER` | `smtp` |
| `SMTP_HOST` | `smtpout.secureserver.net` |
| `SMTP_PORT` | `465` |
| `SMTP_SECURITY` | `SslOnConnect` |
| `SMTP_USER` | `support@tervoxtech.com` |
| `SMTP_PASS` | Contraseña del buzón de correo profesional, no la contraseña de acceso a GoDaddy |
| `MAIL_FROM` | `support@tervoxtech.com` |
| `MAIL_FROM_NAME` | `TERVOX` |
| `CONTACT_TO` | `support@tervoxtech.com` |

Estos son los [ajustes oficiales de GoDaddy para Professional Email](https://www.godaddy.com/en-ca/help/set-up-third-party-plugins-or-websites-using-smtp-settings-42788). El envío no depende de Enable Sending ni de las verificaciones de Resend. La cuenta debe existir, permitir autenticación y envío SMTP y conservar su configuración de correo en GoDaddy. No se cambian los registros DNS. No desactives la validación TLS.

En `website/appsettings.Local.json`, agrega `"SMTP_PASS": "tu contraseña del buzón"` conservando las otras propiedades. El resto de valores ya está en `appsettings.json`. Reinicia la aplicación. No introduzcas contraseñas en HTML, JavaScript, Git ni por chat. El archivo local está excluido de Git, Docker y publicación. `.env.example` es una referencia: la aplicación no carga archivos `.env` automáticamente. En producción usa las variables del alojamiento.

El servidor donde se aloja el sitio debe permitir conexiones SMTP salientes. En [Railway SMTP solo está disponible en Pro o superior](https://docs.railway.com/networking/outbound-networking#email-delivery); después de subir de plan es necesario volver a desplegar. Configurar GoDaddy no evita esta restricción del alojamiento.

Si prefieres Resend, configura explícitamente `EMAIL_PROVIDER=resend`, `RESEND_API_KEY` y un dominio remitente verificado. No existe cambio automático de proveedor cuando SMTP falla.

### Confirmación al cliente

Cada solicitud válida genera dos correos independientes: la notificación interna para `CONTACT_TO` y, después de que esta sea aceptada, el agradecimiento al correo introducido por el visitante. La confirmación en inglés incluye saludo con nombre y apellido, agradecimiento formal, aviso de respuesta a la brevedad, resumen de los campos y firma del equipo TERVOX. No se presume género ni título del visitante.

El logo original se adjunta dentro del correo como imagen inline CID desde `EmailAssets/tervox-logo.png`, sin depender de imágenes externas. Se incluyen versiones HTML y texto plano. La respuesta al correo interno llega al visitante; la respuesta a la confirmación llega a `MAIL_FROM`.

La respuesta de la API incluye `confirmationSent`. Si falla el correo interno devuelve 503 y no confirma al cliente una solicitud no recibida. Si el interno se acepta pero falla la confirmación devuelve 202, `ok=true`, `confirmationSent=false`, y el formulario informa ese fallo sin afirmar que se envió el agradecimiento. No hay reintento automático en segundo plano. Un reintento con el mismo identificador y datos solo reenvía el mensaje pendiente durante la vida de la entrada en caché.

La protección contra duplicados conserva hasta 1,000 estados durante 24 horas en memoria de una instancia; no almacena el contenido del formulario en esa caché. No es una bandeja de salida persistente: reinicios, varias réplicas o un corte ambiguo tras la aceptación SMTP pueden producir duplicados. Para garantías duraderas, añade una bandeja de salida compartida. Resend mantiene además su propia clave de idempotencia por mensaje.

Sin configuración válida, el formulario informa indisponibilidad. La aceptación por SMTP o Resend no garantiza llegada a la bandeja de entrada; revisa también spam y los registros del proveedor. No se ha comprobado entrega real sin configurar el buzón.

## Publicación

```powershell
dotnet publish -c Release -o ./publish
```

El servidor necesita ASP.NET Core 9 o ejecutar el Dockerfile incluido. El constructor de sitios de GoDaddy y un alojamiento exclusivo para PHP no ejecutan este proyecto. Puedes mantener el dominio en GoDaddy y alojar este sitio en Railway.

En Railway crea un servicio independiente con **Root Directory `/website`**, usa su Dockerfile y la ruta de salud `/health`. Si seleccionas explícitamente el archivo de configuración desde la raíz del repositorio, indica `/website/railway.json`. Añade las variables de correo y después conecta el dominio personalizado. No reemplaces el servicio de FleetManager. El puerto se toma de `PORT`.

En producción usa HTTPS. Si el alojamiento termina HTTPS en un proxy, configura `TRUSTED_PROXY_IPS` con sus direcciones IP, separadas por comas, para que ASP.NET reconozca el protocolo y pueda emitir la cookie segura del formulario. No confíes en direcciones de proxy arbitrarias. El límite predeterminado es cinco envíos por minuto y dirección IP, por instancia; para varias réplicas hace falta un límite compartido en el alojamiento.

Puedes configurar `DATA_PROTECTION_KEYS_PATH` con una carpeta privada y persistente del servidor para conservar los tokens entre reinicios. Esa carpeta debe ser escribible por la aplicación y quedar fuera de `wwwroot`; en varias réplicas comparte las claves y protégelas mediante el almacenamiento del alojamiento.

## Implementación

La página Pricing distingue la app del conductor de las funciones GPS: seguimiento GPS en vivo, geofencing y live ETA se indican como funciones en desarrollo, fuera de los planes actuales. El precio base sigue siendo USD 1,100 al mes. `wwwroot/js/pricing.js` calcula descuentos secuenciales (19% combinado), importe de cada factura y total del contrato, distinguiendo pagos anuales de un contrato de 24 meses. No se cambiaron las tarifas ni las reglas de descuento.

El botón Sign in abre `/login` en el mismo dominio de la web. La página `wwwroot/login.html` presenta el logo de TERVOX y el diseño del acceso, sin autenticación por ahora. Los campos y el botón están deshabilitados; no hay envío de contraseñas, llamadas de autenticación, iframe ni redirección a otro dominio. `/sign-in` también muestra la misma página sin redirigir. El logo utiliza `/assets/tervox-logo.png`. Esta pantalla no depende de `TERVOX_APP_URL` ni requiere desplegar la aplicación principal.

- `POST /api/contact`: reemplaza el PHP y responde `{ "ok": true/false, "message": "..." }`.
- `POST /contact.php`: alias en C# para compatibilidad; requiere el mismo token de formulario.
- `GET /api/contact/token`: prepara el token antifalsificación; `wwwroot/js/contact.js` lo utiliza automáticamente.
- Valida campos, evita encabezados de correo inyectados, codifica el contenido HTML y limita solicitudes y tamaño del formulario.
- El remitente y destinatario interno se fijan en el servidor; el correo del visitante se usa para responder y enviar la confirmación.

El video opcional `wwwroot/assets/quarry-operation.mp4` no estaba incluido en los archivos originales; se conserva la imagen alternativa.

## Asistente de inteligencia artificial

El chat usa OpenAI Responses desde C#, con contexto reciente de hasta cinco intercambios. Configura en el servidor:

| Variable | Valor |
| --- | --- |
| `OPENAI_API_KEY` | Clave privada de tu proyecto de OpenAI |
| `OPENAI_MODEL` | `gpt-6-luna` por defecto; debe estar disponible en tu proyecto y admitir `reasoning.effort=none` |
| `AI_REQUESTS_PER_MINUTE` | `8` por IP e instancia |
| `AI_DAILY_REQUEST_LIMIT` | `200` llamadas por instancia y día UTC |

La clave de OpenAI es distinta a la de Resend. Obtén una clave en [OpenAI](https://platform.openai.com/api-keys) y configura créditos y límites de uso en ese proyecto. [La facturación de la API es independiente de ChatGPT](https://developers.openai.com/api/docs/quickstart). No pegues la clave en el navegador, JavaScript ni Git.

Si OpenAI devuelve `credit_balance_exhausted` o `insufficient_quota`, revisa los créditos de la organización en el [panel de facturación de la API](https://platform.openai.com/settings/organization/billing/overview). Una clave válida y acceso al modelo no implican saldo disponible. En Development se muestran indicaciones concretas para créditos, clave, modelo o contraseña SMTP pendiente; en Production se conservan mensajes generales sin revelar configuración ni errores brutos del proveedor.

Para desarrollo puedes guardar estas propiedades en `appsettings.Local.json` junto a las del correo y reiniciar `dotnet run`. En Railway usa las variables del servicio `website`. La aplicación muestra indisponibilidad si falta la clave; no sustituye fallos por respuestas simuladas. No se ha verificado una respuesta real del modelo sin una clave configurada.

La información autorizada se encuentra en `Knowledge/tervox.md`, fuera de la carpeta pública, y se copia al publicar. Actualízala si cambian los productos o los precios de la landing. Las instrucciones distinguen funciones propuestas y piloto de funciones desplegadas, y envían las dudas no documentadas al equipo comercial. El modelo no consulta la base de datos, no usa herramientas y no puede cambiar datos ni registrar solicitudes.

`POST /api/chat` recibe `{ "messages": [{ "role": "user", "content": "What is TERVOX?" }] }`. Requiere la cookie y el encabezado `X-CSRF-TOKEN` obtenido con `GET /api/chat/token`; el navegador lo gestiona automáticamente. `GET /api/chat/status` indica si hay configuración local suficiente, sin consultar el proveedor ni validar la clave.

Los límites incluyen 1,000 caracteres por pregunta, once mensajes por petición, 12,000 caracteres de conversación, 800 tokens de salida y cuatro llamadas simultáneas por instancia. El contador diario incluye intentos al proveedor, también fallidos, y se reinicia al reiniciar el proceso. Estos controles no sustituyen los límites del proyecto de OpenAI; con varias réplicas usa un límite compartido en el alojamiento.

El historial se conserva solo en memoria de la página y se elimina al recargar o pulsar Clear chat. Las preguntas y el contexto reciente se envían a OpenAI; se solicita `store=false`, pero eso no equivale a retención cero en el proveedor. Consulta sus [controles de datos](https://developers.openai.com/api/docs/guides/your-data). La aplicación no registra el texto de las conversaciones. Las respuestas se muestran como texto, sin ejecutar HTML. No compartas datos confidenciales en este chat público.

## Verificación

```powershell
dotnet build
dotnet run --project tests/Tervox.Website.Checks.csproj
```

Las verificaciones de correo e IA usan proveedores simulados; no envían correos ni consumen la API real de OpenAI.
