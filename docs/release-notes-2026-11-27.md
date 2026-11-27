# Cambios integrados para la siguiente publicación

## Planificación financiera y cuentas

- Calendario y lista de movimientos unificados; accesos antiguos redirigen a la planificación.
- Celdas uniformes con indicador de eventos adicionales, historial visible y arrastre/edición por mes.
- Carga coordinada y descarte de respuestas antiguas; alertas y recarga ordenadas.
- Control configurable de saldo de referencia por cuenta; intereses de descubierto independientes por mes y base diaria limitada, sin cargos sobre saldos positivos.
- Préstamos con cuotas, cancelación y fechas; pagos vinculados a sus registros.
- Deudas personales, intereses y recomendaciones de devolución compatibles con el límite de descubierto.
- Cuentas a cobrar con períodos de resumen/cobro, últimas cuotas y descuentos mensuales; registros de cierre independientes de los consumos originales.
- Presupuestos con distribución de calendario, modal reorganizado y categorías informativas excluidas de los cálculos.

## Tarjetas

- Monedas relacionadas agrupadas por tarjeta y conversión USD a ARS con cotización correspondiente.
- Totales según filtros, selección por tarjeta y atribución de consumos.
- Cierre de resumen persistido y editable; desglose de impago, consumos, financiación e impuestos.
- Reglas configurables de pago mínimo, límite de financiación y simulación de seis períodos.
- Eliminado el acceso al simulador en la planificación; permanece en tarjetas.

## Privacidad y seguridad

- Botón global para ocultar importes con preferencia local y soporte para contenido dinámico.
- Aislamiento entre usuarios en tarjetas, tareas y presupuestos; validación de relaciones.
- Contraseñas PBKDF2 con actualización compatible de hashes anteriores, verificación de contraseña actual, bloqueo temporal y límites de solicitudes.
- Recuperación y confirmación de correo con tokens de uso único; revocación de sesiones y antiforgery.
- Catálogo global de categorías administrado por rol; escape de texto y errores sin detalles internos.
- Logs de rendimiento sin payloads sensibles; configuración local y claves excluidas de publicación.

## Validación

62 comprobaciones de seguridad, 390 verificaciones financieras y 16 archivos de pruebas frontend. Compilación y pruebas de integración de vistas/rutas sin iniciar servidores. Detalles en qa-security-hardening-2026-11-26.md.

## Antes de implementar en el VPS

La subida del código no despliega la aplicación ni cambia la base del VPS.

- Respaldar la base y revisar las migraciones nuevas antes del reinicio: la aplicación ejecuta Database.Migrate al arrancar.
- Configurar ConnectionStrings__DefaultConnection para SQL Server, credenciales de correo/proveedores y Security__PublicBaseUrl con HTTPS canónico; establecer AllowedHosts explícitos. appsettings.Local.json sólo se carga en desarrollo y no se publica.
- Configurar HTTPS, proxy confiable y persistencia/protección de claves Data Protection. DPAPI sólo protege claves nuevas en Windows; para Linux preparar protección en reposo apropiada.
- La migración de seguridad invalida sesiones/enlaces antiguos y redacta payloads históricos de rendimiento. Los usuarios deberán volver a ingresar; los hashes se actualizan al iniciar sesión.
- Revisar cuentas duplicadas preexistentes, copias de logs, historial de secretos y rotación de credenciales si corresponde. Estas acciones no se ejecutaron en esta entrega.
- Probar en el destino login/registro, correo, aislamiento entre usuarios y pagos antes de habilitar su uso habitual.

La configuración histórica de contenedores debe revisarse: la aplicación utiliza EF Core con SQL Server; no se debe asumir compatibilidad con PostgreSQL sólo por un archivo docker-compose anterior.
