# Auditoría de autenticación y endpoints — SistemaGastos

Fecha: 26/11/2026. Revisión del árbol principal del workspace; no se auditó el worktree histórico como aplicación objetivo.

## Resultado y límites

Se identificaron fallos críticos de autorización entre usuarios. La autenticación en sí no basta para aislar los registros. No se observaron datos reales ni se ejecutaron peticiones contra la aplicación. No se inició servidor, no se abrieron puertos y no se modificó código funcional ni base de datos. No es un pentest del despliegue ni una garantía de ausencia de otras vulnerabilidades.

Se revisaron 19 controladores (18 con Authorize; Auth es público), middleware de autenticación/errores, registro y recuperación, handlers relevantes, validación, configuración y renderizado de tareas. Los hallazgos proceden de trazas de código; las pruebas offline reproducen específicamente el envío de IDs arbitrarios en perfil y contraseña.

## Hallazgos priorizados

### SEC-01 — Crítica: Cambio de contraseña de otro usuario y posible toma de cuenta

POST /Users/UpdatePassword exige sesión, pero toma UserID del cuerpo. El handler carga ese usuario sin compararlo con la identidad autenticada. CurrentPassword no se envía al comando ni se valida. Una cuenta autenticada puede apuntar a otra cuenta, incluida una administradora, y establecerle una contraseña.

Evidencia: [SistemaGastos.WebApp/Controllers/UsersController.cs:44](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.WebApp/Controllers/UsersController.cs:44); [SistemaGastos.Application/Features/Users/Handlers/UserManagementHandler.cs:37](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.Application/Features/Users/Handlers/UserManagementHandler.cs:37).

Corrección: Usar exclusivamente el ID de la sesión para el cambio propio; verificar la contraseña actual. Separar cualquier reset administrativo con política Admin y auditoría. No confiar en IDs de usuario del cliente.

### SEC-02 — Alta: Modificación del correo de otra cuenta

POST /Users/UpdateInfo acepta el ID del cliente y actualiza el correo sin control de propietario. Tampoco vuelve a exigir confirmación del nuevo correo ni verifica su unicidad. Se puede alterar la identidad de contacto de otra cuenta. No se afirma toma de cuenta mediante recuperación porque el endpoint final de reset está ausente.

Evidencia: [SistemaGastos.WebApp/Controllers/UsersController.cs:36](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.WebApp/Controllers/UsersController.cs:36); [SistemaGastos.Application/Features/Users/Handlers/UserManagementHandler.cs:27](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.Application/Features/Users/Handlers/UserManagementHandler.cs:27).

Corrección: Obtener ID de sesión, validar formato y unicidad, pedir reautenticación y confirmar el nuevo correo antes de reemplazar el anterior.

### SEC-03 — Crítica: Acceso y alteración de consumos y saldos ajenos en tarjetas

Create carga AccountID sin propietario; Edit carga el consumo por ID y su nueva cuenta por ID; Delete selecciona IDs sin usuario; GetTransactionForm lee consumo y personas compartidas por ID. Los comandos de escritura no reciben ni consultan la identidad actual. No hay filtro global de propietario en ApplicationDbContext. Un usuario autenticado puede leer, insertar, modificar o borrar registros ajenos y alterar balances. El antiforgery global protege contra CSRF, pero no resuelve este acceso entre usuarios.

Evidencia: [SistemaGastos.Application/Features/CreditCardTransactions/Handlers/CreateBulkCreditCardTransactionsHandler.cs:32](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.Application/Features/CreditCardTransactions/Handlers/CreateBulkCreditCardTransactionsHandler.cs:32); [SistemaGastos.Application/Features/CreditCardTransactions/Handlers/UpdateCreditCardTransactionHandler.cs:26](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.Application/Features/CreditCardTransactions/Handlers/UpdateCreditCardTransactionHandler.cs:26); [SistemaGastos.Application/Features/CreditCardTransactions/Handlers/DeleteCreditCardTransactionHandler.cs:21](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.Application/Features/CreditCardTransactions/Handlers/DeleteCreditCardTransactionHandler.cs:21); [SistemaGastos.Application/Features/CreditCardTransactions/Handlers/GetCreditCardTransactionFormHandler.cs:40](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.Application/Features/CreditCardTransactions/Handlers/GetCreditCardTransactionFormHandler.cs:40).

Corrección: Filtrar cada lectura/escritura por Account.UserID de sesión. Validar que cuenta destino y personas compartidas pertenezcan al mismo usuario y que la cuenta sea TC. Rechazar lotes con cualquier ID ajeno y revertir toda la operación.

### SEC-04 — Alta: Contraseñas y tokens pueden quedar guardados en logs

PerformanceBehavior registra el objeto completo y guarda JSON en PerformanceLog cuando el handler tarda 500ms o más. LoginUserQuery contiene Password; RegisterUserCommand contiene Password; ChangeUserPasswordCommand contiene NewPassword; comandos de confirmación contienen tokens. Por tanto los secretos pueden persistirse sin hash en DB y logging. La condición temporal está confirmada; no se inspeccionaron logs reales para determinar si ya sucedió.

Evidencia: [SistemaGastos.Application/Behaviors/PerformanceBehavior.cs:40](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.Application/Behaviors/PerformanceBehavior.cs:40); [SistemaGastos.Application/Behaviors/PerformanceBehavior.cs:31](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.Application/Behaviors/PerformanceBehavior.cs:31).

Corrección: Registrar metadatos permitidos por lista explícita; excluir contraseñas, tokens y credenciales en todos los canales. Revisar y sanear logs existentes mediante una tarea controlada y evaluar rotación de secretos expuestos.

### SEC-05 — Alta: Hash de contraseñas rápido y sin salt

Se usa SHA-256 directo, determinista, sin salt ni factor de trabajo. Ante acceso a hashes, facilita ataques fuera de línea. No es cifrado reversible, pero no es almacenamiento adecuado de contraseñas.

Evidencia: [SistemaGastos.Application/Helpers/SecurityHelper.cs:10](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.Application/Helpers/SecurityHelper.cs:10); [SistemaGastos.Application/Features/Auth/Handlers/LoginUserHandler.cs:16](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.Application/Features/Auth/Handlers/LoginUserHandler.cs:16).

Corrección: Migrar a PasswordHasher de ASP.NET Core con PBKDF2 versionado o Argon2id. Mantener verificación heredada temporal y recalcular al iniciar sesión correctamente; ampliar la columna Password si hace falta.

### SEC-06 — Alta: Login sin límite de intentos y registro sin política robusta en servidor

Hay rate limiting en registro y reenvío de confirmación, pero no en Login ni ForgotPassword. No se encontró bloqueo por intentos ni rate limiter global. RegisterUserCommand sólo tiene EmailAddress y no exige longitud mínima ni Required explícito para sus strings inicializados vacíos; no hay validadores Auth. Las restricciones JavaScript/HTML no protegen requests directos. El hash de cadena vacía se calcula normalmente.

Evidencia: [SistemaGastos.WebApp/Controllers/AuthController.cs:30](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.WebApp/Controllers/AuthController.cs:30); [SistemaGastos.WebApp/Program.cs:126](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.WebApp/Program.cs:126); [SistemaGastos.Application/Features/Auth/Commands/RegisterUserCommand.cs:10](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.Application/Features/Auth/Commands/RegisterUserCommand.cs:10).

Corrección: Validación de usuario/correo/contraseña en servidor, mínimos y máximos; límites combinados por IP y cuenta con bloqueo temporal progresivo; limitar recuperación sin facilitar bloqueo permanente por terceros.

### SEC-07 — Media: Lectura de tareas ajenas por ID

GET /Todo/GetTaskForm?id=... devuelve la tarea por ID sin filtrar UserID. Guardar/toggle/borrar tienen controles de propietario; la lectura del formulario no.

Evidencia: [SistemaGastos.WebApp/Controllers/TodoController.cs:36](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.WebApp/Controllers/TodoController.cs:36); [SistemaGastos.Application/Features/TodoTasks/Handlers/GetTaskByIdHandler.cs:13](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.Application/Features/TodoTasks/Handlers/GetTaskByIdHandler.cs:13).

Corrección: Pasar identidad del servidor y buscar ID + UserID; responder 404 para recursos inexistentes o ajenos.

### SEC-08 — Media: Sesiones anteriores siguen válidas tras cambiar la contraseña

OnValidatePrincipal consulta estado, baja y rol, pero no versión de credenciales. Cambiar contraseña no invalida cookies previas. La expiración de 60 minutos con renovación predeterminada no equivale a revocación ni a un límite absoluto.

Evidencia: [SistemaGastos.WebApp/Program.cs:93](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.WebApp/Program.cs:93); [SistemaGastos.Application/Features/Users/Handlers/UserManagementHandler.cs:40](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.Application/Features/Users/Handlers/UserManagementHandler.cs:40).

Corrección: SecurityStamp o versión de sesión persistida, incluida en claims y validada; incrementarla al cambiar/restablecer contraseña o revocar sesiones. Definir plazo absoluto además de inactividad.

### SEC-09 — Media: Login excluido de antiforgery y logout permitido por GET

Login POST ignora el filtro global; permite login CSRF si la víctima envía un formulario externo. Logout no restringe verbo y puede cerrar sesión mediante navegación GET. SameSite=Lax no sustituye validar CSRF en login y no impide navegación GET de nivel superior.

Evidencia: [SistemaGastos.WebApp/Controllers/AuthController.cs:29](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.WebApp/Controllers/AuthController.cs:29); [SistemaGastos.WebApp/Controllers/AuthController.cs:175](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.WebApp/Controllers/AuthController.cs:175).

Corrección: Restaurar token antiforgery en login. Logout exclusivamente POST con token; actualizar sus enlaces/formularios.

### SEC-10 — Media: Recuperación de contraseña incompleta y enlace basado en Host

ForgotPassword guarda ResetToken en texto y envía /Auth/ResetPassword, pero no existe acción ResetPassword en los controladores revisados. El flujo no completa la recuperación. Confirmación y recuperación construyen URLs desde Request.Host; los archivos locales configuran AllowedHosts="*". La explotación de Host depende de validación del proxy/hosting, no verificada.

Evidencia: [SistemaGastos.Application/Features/Auth/Handlers/ForgotPasswordHandler.cs:33](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.Application/Features/Auth/Handlers/ForgotPasswordHandler.cs:33); [SistemaGastos.WebApp/Controllers/AuthController.cs:166](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.WebApp/Controllers/AuthController.cs:166).

Corrección: Completar reset con token aleatorio hasheado, expiración UTC, uso único y revocación de sesiones; configurar URL pública confiable y hosts explícitos. Limitar solicitudes de correo.

### SEC-11 — Media: Categorías compartidas modificables por cualquier usuario

Las categorías forman un catálogo global sin propietario. Sólo se exige sesión para guardar/eliminar. Cualquier usuario puede cambiar nombre o tipo de una categoría usada por otros; Type se utiliza para decidir ingreso/gasto en los handlers de saldos. Si el catálogo debe ser compartido, su mantenimiento no debería quedar abierto a todas las cuentas.

Evidencia: [SistemaGastos.WebApp/Controllers/CategoryController.cs:11](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.WebApp/Controllers/CategoryController.cs:11); [SistemaGastos.Application/Features/Categories/Handlers/SaveCategoryHandler.cs:33](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.Application/Features/Categories/Handlers/SaveCategoryHandler.cs:33); [SistemaGastos.Application/Features/Categories/Handlers/DeleteCategoryHandler.cs:13](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.Application/Features/Categories/Handlers/DeleteCategoryHandler.cs:13).

Corrección: Definir catálogo global administrado por rol Admin, o categorías de usuario con propietario. No modificar Type de categorías históricas sin reglas y validación de integridad.

### SEC-12 — Media: Contenido de tareas interpolado como HTML

Título y descripción guardados se interpolan directamente en HTML y se insertan con jQuery append. Puede ejecutar contenido activo al renderizar la propia lista. No se confirmó un canal para introducirlo en la lista de otro usuario; no se presenta como XSS entre cuentas demostrado.

Evidencia: [SistemaGastos.WebApp/wwwroot/js/Todo.js:119](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.WebApp/wwwroot/js/Todo.js:119); [SistemaGastos.WebApp/wwwroot/js/Todo.js:137](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.WebApp/wwwroot/js/Todo.js:137); [SistemaGastos.WebApp/wwwroot/js/Todo.js:58](C:/Users/Tomas/source/repos/SistemaGastos1.0/SistemaGastos.WebApp/wwwroot/js/Todo.js:58).

Corrección: Insertar texto mediante textContent/.text o escape HTML estricto. No permitir HTML si el producto no lo necesita. Añadir una política CSP compatible como defensa adicional.

## Riesgos adicionales y verificaciones pendientes

- Cookies: sesión configurada con SecurePolicy.None; cookie de autenticación no fija SecurePolicy.Always (usa comportamiento predeterminado). Revisar HTTPS real detrás del proxy y marcar ambas Secure en producción. No se comprobó interceptación de tráfico ni cabeceras del despliegue.

- Claves Data Protection: persistidas en carpeta keys sin protección explícita en reposo; ACL/volumen y configuración efectiva del hosting no verificados. La carpeta está fuera de wwwroot, lo cual es positivo. El fallback efímero puede invalidar sesiones tras reinicio.

- Identidad administrativa: CurrentUserService.IsAdmin también confía en el nombre configurado de MiniProfiler. SystemAlerts permite ese fallback, mientras Users exige rol Admin. Unificar criterios; no se demostró suplantación del nombre en esta auditoría.

- Relaciones de gastos/ingresos fijos: el registro base filtra usuario en varios handlers, pero para gastos no préstamo se asignan AccountID/PersonID desde el cliente sin validación de propiedad uniforme; préstamo sí valida cuenta en LoanProjectionHelper. Revisar cada asociación antes de dar por cerrado el aislamiento y probar pagos sobre relaciones manipuladas.

- Manejo de errores: middleware clasifica InvalidOperationException como 400 y expone mensaje/detalle incluso en producción; puede revelar expresiones LINQ y estructura interna. Varios controladores devuelven ex.Message directamente. Mantener mensajes de negocio explícitos y ocultar fallos de infraestructura.

- Secretos: se detectaron valores de configuración sensibles locales, sin copiarlos a este informe. appsettings.Development.json está versionado; appsettings.json no figura en git ls-files. Revisar credenciales reales en historial/publicación y moverlas a configuración de entorno. No se determinó si los valores ya fueron expuestos fuera de este workspace.

- Registro comprueba unicidad mediante AnyAsync, pero no hay índices únicos de Username/Email en la configuración/snapshot revisados. Resolver normalización, concurrencia y cuentas eliminadas antes de agregar constraints.

- No se hizo escaneo de dependencias ni prueba de cabeceras, certificados, proxy, CORS real, permisos SQL, archivos publicados o ataques de carga. Esos controles quedan pendientes de un entorno autorizado de pruebas.

## Controles que ya existen

- Authorize en los 18 controladores funcionales; acciones administrativas de Users con rol Admin.

- Filtro global AutoValidateAntiforgeryToken para métodos de escritura salvo exclusión explícita de login.

- Cookies validadas contra usuario activo, no eliminado y rol actual en cada validación de principal.

- Registro fija Role=User y requiere confirmar correo antes de activar/iniciar sesión.

- Confirmación de email usa 32 bytes aleatorios y almacena hash del token; reenvío tiene cooldown y respuesta neutra.

- Registro y reenvío tienen límites por IP; Turnstile está habilitado en configuración base y deshabilitado en desarrollo.

- Transferencias validan propiedad de ambas cuentas; movimientos normales filtran cuenta/usuario en lectura y edición. Estos patrones son reutilizables para TC.

## Pruebas ejecutadas

Harness aislado en .dotnet-codex/security-audit, con IMediator simulado. Invoca los controladores reales sin hospedar aplicación. Se comprobó que UpdatePassword reenvía UserID arbitrario y omite CurrentPassword y que UpdateInfo reenvía ID arbitrario. No escribe ni cambia ninguna contraseña real. Resultado adjunto: [security-audit-offline-results.json](security-audit-offline-results.json).

El registro de rutas/atributos y la revisión de handlers no sustituyen pruebas HTTP con dos usuarios. No se ejecutaron suites financieras al no cambiar lógica de producto.

## Orden de corrección recomendado

1. SEC-01/02/03: identidad de sesión y aislamiento completo, incluidas relaciones; agregar regresiones A/B/administrador antes de habilitar uso multiusuario.

2. SEC-04: retirar secretos de logs y revisar exposición previa; SEC-05/06: migración de hash y protección de autenticación.

3. SEC-07/08/09/10: lecturas, revocación, CSRF y recuperación completa.

4. SEC-11/12 y configuración del despliegue; luego pruebas HTTP aisladas con datos descartables y matriz de permisos.

## Referencias de criterio

- [OWASP — IDOR Prevention](https://cheatsheetseries.owasp.org/cheatsheets/Insecure_Direct_Object_Reference_Prevention_Cheat_Sheet.html): comprobar autorización sobre cada objeto usando la identidad del servidor.

- [OWASP — Password Storage](https://cheatsheetseries.owasp.org/cheatsheets/Password_Storage_Cheat_Sheet.html): algoritmos lentos con salt; SHA-256 directo no adecuado para contraseñas.
