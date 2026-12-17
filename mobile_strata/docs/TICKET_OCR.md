# Captura automática de tickets — 1.3.2+9

La web del conductor inicia OCR al elegir una foto y completa únicamente Ticket number y Net US short tons. Ya no exige bruto y tara. El usuario compara los dos valores con el original y confirma antes de enviar; una edición invalida esa confirmación. Se conserva el original y el texto OCR para revisión de Dispatch. La lectura web descarga el motor y el idioma desde CDN y necesita conexión inicial; si falla, se permite completar los dos campos manualmente.

Flutter Android/iOS conserva ML Kit, recuperación de fotos y cola de envío. El formulario autocompleta solo número y toneladas; los demás datos son opcionales. Se comparan las versiones de texto por líneas y por bloques para elegir la que recupera más de esos dos datos. El total impreso aislado (ejemplo 23.93 Ton) sirve de respaldo cuando las columnas llegan separadas. No se acepta un total ambiguo ni una conversión métrica implícita. El cálculo opcional de pesos permanece disponible manualmente.

Verificación local: OCR web real sobre la foto adjunta Heidelberg/Rosser: BOL 1962573648, neto 23.93. Pruebas JS de tablas, identificadores separados, coma decimal, ambigüedad y unidades métricas; Chrome de selección/autocompletado/confirmación/envío y sincronización; 12 pruebas Flutter de parser, servicios de imagen y formularios cámara/galería; análisis Flutter sin incidencias. No se probó ML Kit en teléfono físico desde Windows ni se generó IPA.

Despliegue: publicar vistas y JS juntos para la web; compilar e instalar Flutter 1.3.2+9 en Android e iOS. La corrección nativa no llega a instalaciones anteriores únicamente publicando Railway.

## Límite por carga asignada

La captura se oculta cuando los tickets del trabajo alcanzan plannedLoads (o requestedLoads del mismo trabajo en registros antiguos). 1/1 y 2/2 mantienen la lista de tickets y fotos originales, pero retiran el formulario para crear otro. 1/2 mantiene la captura. Las apps nativas también cuentan sus tickets pendientes de sincronización y bloquean la cola de una segunda captura si todas las cargas están ocupadas. No se cuenta el total de cargas de la orden. La API aplica el mismo límite bajo el bloqueo transaccional existente, incluyendo tickets históricos sin id_job del trabajo legado. Dispatch puede autorizar cargas adicionales; al sincronizar, vuelve a estar disponible la captura. La cuota no impide detener GPS ni completar el trabajo.

Verificado con Chrome (1/1, 1/2, 2/2, ticket existente visible) y Flutter (cuotas, cero cargas, trabajo cancelado, pendiente sin conexión, cámara/galería). Compilar e instalar la actualización nativa junto con la publicación de web/API.

## Anular y reemplazar — 1.3.3+10

En la web del conductor, pulsar el ticket abre su imagen y las acciones Replace ticket / Void ticket. Se pide confirmar que el original se anulará ahora y conservará su historial. Replace libera la carga y lleva a la captura del nuevo documento; si se cancela la selección, la carga queda disponible y el original sigue Voided. Android/iOS ofrece estas acciones en el menú de la vista de imagen del ticket en History. La anulación requiere conexión y no se simula sin confirmación del servidor.

La API comprueba el token del trabajo, propiedad del ticket, estado del trabajo y revisión del documento. Conserva el registro, número, pesos, foto, tarifas y aprobación histórica; marca Voided y guarda autor, fecha y estado anterior. Libera su planned_load e invalida aprobaciones del trabajo/pagable/cobrable. El ticket anulado sale de los cálculos aprobados y del reporte, pero permanece en el historial. No puede reaprobarse ni editarse por las rutas antiguas. No modifica pagos o facturas de proveedores externos.

Una nueva captura usa la carga libre, puede repetir el número del documento anulado y comienza Captured (o Flagged si se detecta una discrepancia), nunca Approved. Los reintentos de anulación son idempotentes y no liberan un slot ya ocupado por el reemplazo. El nuevo ticket requiere aprobación de Dispatch. No se requiere borrar datos ni agregar un nuevo esquema: usa status, review_data y planned_load existentes.

Verificación: 116 comprobaciones PostgreSQL aisladas, Chrome de apertura/confirmación/reemplazo/cupo/historial, 13 pruebas Flutter y análisis Flutter sin incidencias. Publicar API, vistas y JS juntos, y compilar/reinstalar Flutter 1.3.3+10. No se desplegó producción ni se probó el flujo en un teléfono físico desde esta sesión.
