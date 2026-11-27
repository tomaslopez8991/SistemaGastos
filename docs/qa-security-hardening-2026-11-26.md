# QA — Correcciones de seguridad de autenticación y endpoints

Fecha: 26/11/2026. Implementación en el árbol principal. Uso actual local confirmado por el usuario. No se inició aplicación ni servidor, no se abrieron puertos, no se consultó ni modificó la base real, no se enviaron correos reales.

## Cambios implementados

| Auditoría | Corrección |
|---|---|
| SEC-01 | Perfil obtiene ID de sesión. Servicio comprueba identidad y contraseña actual antes del cambio. Sin reset administrativo implícito. |
| SEC-02 | Cambio de correo autenticado con contraseña actual y confirmación enviada a la nueva dirección; el correo anterior permanece hasta confirmar. Unicidad validada dentro de transacción serializable. |
| SEC-03 | Lecturas y escrituras TC filtradas por propietario. Validación de cuenta de destino TC y personas. Lotes con IDs ajenos rechazados completos antes de alterar saldos. |
| SEC-04 | PerformanceBehavior registra únicamente nombre de handler y duración, sin serializar requests. Migración redacta payloads históricos de PerformanceLog conservando tiempos. |
| SEC-05 | PBKDF2-SHA256, 600.000 iteraciones, salt aleatorio y comparación constante; hash cabe en columna actual. Login reconoce SHA-256 heredado y lo actualiza sin pedir cambio de contraseña. No se aceptan contraseñas vacías. |
| SEC-06 | Contraseñas nuevas de 12 a 128 caracteres y validación de usuario/correo en servidor. Límites por IP en login, recuperación y cambios sensibles. Bloqueo temporal de cuenta tras 5 fallos, 15 minutos; concurrencia optimista sobre contador. |
| SEC-07 | Lectura de tareas filtrada por propietario. |
| SEC-08 | Versión de sesión en DB/claims. Contraseña, rol, estado/baja y correo confirmado revocan sesiones anteriores. Duración absoluta 12 horas además de expiración por inactividad. |
| SEC-09 | Login con antiforgery; logout sólo POST y token, menú actualizado a formulario. Remember me enviado explícitamente. |
| SEC-10 | Recuperación completa con token aleatorio hasheado, vencimiento UTC, uso único y revocación. Enlaces públicos desde URL HTTPS confiable; fallback exclusivamente localhost en desarrollo. |
| SEC-11 | Catálogo global: modificación/formulario sólo Admin en controlador y servicio; usuarios normales conservan visualización. No se permite cambiar Type de categorías utilizadas. |
| SEC-12 | Escape de título/descripción de tareas; refuerzo adicional en grillas de movimientos/TC y opciones del calendario. Notificaciones serializadas como JSON y título textual. |

Adicionalmente:

- Se detectó y corrigió el acceso por ID al formulario y detalle de presupuestos. El detalle ya no consulta movimientos de otro usuario.
- Relaciones de cuenta/persona/categoría validadas en gastos e ingresos fijos, planificación y movimientos; cuenta de intereses y origen de transferencias validados. Pagos validan también relaciones de registros históricos.
- Administración depende exclusivamente del rol, sin fallback por nombre. MiniProfiler requiere rol Admin y nombre configurado, después del middleware de autenticación.
- Autorización predeterminada exige sesión, con excepciones explícitas de autenticación y health.
- Cookies HttpOnly y SameSite; Secure obligatorio fuera de desarrollo, compatible con ejecución local. Antiforgery también Secure en producción.
- Cabeceras nosniff, no-store para respuestas dinámicas, referrer same-origin y restricciones de objetos, base, formularios y embebido. La CSP es parcial y compatible con el frontend existente; no se presenta como protección completa frente a XSS.
- Errores de infraestructura no se devuelven textualmente desde controladores. Mensajes de validación controlados permanecen disponibles.
- Claves nuevas Data Protection protegidas con DPAPI en Windows. Carpeta keys excluida de Git y de publicación.
- Credenciales de configuración se conservaron en appsettings.Local.json, ignorado por Git y excluido de publicación. Sólo se carga en desarrollo; variables de entorno y argumentos mantienen prioridad. No se incluyen valores en este informe.
- Registro/cambio/confirmación de correo usan transacción serializable para evitar duplicados por concurrencia a través de la aplicación, sin borrar ni fusionar usuarios existentes.

## Migración y próximo inicio

20261126090000_AuthenticationSecurity agrega PendingEmail, SessionVersion, FailedLoginAttempts y LockoutUntilUtc.

El mecanismo existente Database.Migrate la ejecutará cuando el usuario inicie el sistema. En esta tarea sólo se generó y verificó SQL sin conectarse a una DB.

La migración redacta RequestData histórico, conserva metadatos de rendimiento y anula tokens previos de recuperación/confirmación. Los enlaces anteriores requieren reenvío. Las cookies antiguas no poseen las nuevas claims y se rechazarán; será necesario iniciar sesión otra vez. No modifica movimientos ni importes financieros. La redacción de logs no se revierte mediante Down.

Los hashes heredados se actualizan al ingresar, incluso contraseñas existentes más cortas que la nueva política. Nuevos registros, cambios y recuperación sí exigen 12–128 caracteres.

## Validación ejecutada

- tests/SecurityRegression: 62 comprobaciones aprobadas con EF InMemory, identidades A/B y correo simulado. Incluye acceso cruzado, operaciones propias, reversión de saldos TC, bloqueo de cuenta, upgrade de hash, confirmación y reset con expiración/replay, revocación, Host, metadatos CSRF/Admin y ausencia de secretos en logging/DB.
- Render de vistas Razor reales de login/reset sin hospedar la aplicación: tokens CSRF, longitud 128 y opciones remember me; los campos password no reenvían valores en HTML.
- Migración descubierta y SQL generado offline; snapshot coincide con el modelo actual.
- tests/FinancingRegression: 390 verificaciones aprobadas.
- Node: 16 archivos de pruebas aprobados, incluyendo escape de contenido activo y conservación de tildes.
- PlanningIntegrationRegression: redirecciones históricas, autorización y separación de presupuestos informativos aprobadas sin servidor.
- Build principal aislado: 0 errores; 224 advertencias del proyecto/dependencias. Build del worktree indicado por AGENTS.md: 0 errores/advertencias; ese worktree histórico no es la implementación de esta tarea.
- dotnet test de la solución termina correctamente; las suites ejecutables anteriores se invocaron explícitamente, no se confunde esto con descubrimiento de tests por ese comando.
- git diff --check y verificación de sintaxis JS correctos. Mapa del repositorio actualizado.
- Metadatos MSBuild evaluados sin publicar: appsettings.Local.json tiene CopyToPublishDirectory=Never y no hay claves dentro de los archivos Content.

Se ajustaron fixtures financieros a la identidad requerida por los servicios. La prueba de período de cuentas tenía un extractor desactualizado tras el cambio anterior al cargador programado; ahora invoca el cargador real sin cambiar el comportamiento del módulo.

## Configuración para una publicación futura

Actualmente no necesita un dominio. En desarrollo se permiten localhost/127.0.0.1 y la URL local existente para enlaces. Para publicar configurar por entorno:

- Security__PublicBaseUrl: origen HTTPS canónico del sistema, incluyendo PathBase si corresponde.
- AllowedHosts: nombres explícitos; el comodín global no se incorpora a la lista de hosts confiables.
- ConnectionStrings__DefaultConnection, EmailSettings__Password, BotProtection__Turnstile__SecretKey y credenciales de proveedor: secretos del entorno, nunca appsettings.Local publicado.
- HTTPS/proxy y permisos de la identidad de proceso: comprobar en el hosting real. Fuera de Windows debe configurarse protección de claves en reposo apropiada al entorno.

## Límites y tareas operativas

No se puede afirmar limpieza de secretos en backups, logs externos o historial Git a partir de una corrección del workspace. Si credenciales fueron compartidas o publicadas, corresponde rotarlas con sus proveedores y revisar esas copias. Los archivos históricos de claves ya existentes no se reescriben: DPAPI protege claves nuevas; planificar rotación del keyring al desplegar si existían claves sin cifrar.

No se eliminaron cuentas duplicadas preexistentes ni se cambiaron datos financieros. La verificación de SQL real, proxy, certificados y comportamiento HTTP en un despliegue sigue pendiente; esta validación no inicia la aplicación por indicación del usuario. No se hizo un nuevo escaneo de vulnerabilidades de paquetes.
