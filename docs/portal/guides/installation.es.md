# Instalación del Portal de Cantibeam

*Idiomas: [English](installation.md) · [Nederlands](installation.nl.md) · [Deutsch](installation.de.md) · [Français](installation.fr.md) · Español*

Esta guía es para la persona que instala y mantiene un Portal de Cantibeam: un voluntario con algo de experiencia
con servidores, o la persona de informática de una iglesia. Explica cómo poner el portal en línea, cómo configurarlo y
cómo mantenerlo en funcionamiento. El uso del portal se explica en la [guía del usuario](user-guide.es.md).

## 1. Qué necesita

- **Un servidor** accesible desde internet: un pequeño servidor virtual Linux (1 CPU, 1 GB de memoria y unos pocos
  GB de espacio en disco bastan para una iglesia), Azure App Service, o cualquier ordenador que pueda ejecutar Docker.
- **Un nombre de dominio** para el portal, como `portal.yourchurch.org`, que apunte a ese servidor.
- **Una cuenta de correo para enviar** (SMTP): el portal envía invitaciones, enlaces de confirmación y enlaces para
  restablecer la contraseña. Sirve una cuenta como `noreply@yourchurch.org` en su proveedor de correo.
- **Docker** (recomendado), o el entorno de ejecución ASP.NET Core 10.

El portal guarda todo en una sola **carpeta de datos**: la base de datos, los archivos cifrados y las claves. Decida
dónde estará esa carpeta y cómo se hará su copia de seguridad.

## 2. Inicio rápido con Docker y HTTPS automático

Esta configuración usa dos contenedores: el portal y [Caddy](https://caddyserver.com), un servidor web que obtiene y
renueva un certificado HTTPS por sí mismo.

1. Cree una carpeta para el portal en el servidor y entre en ella:

   ```sh
   mkdir -p /srv/cantibeam-portal/data && cd /srv/cantibeam-portal
   ```

2. Permita que el portal (que se ejecuta como el usuario con id 1654, no como root) escriba en la carpeta de datos:

   ```sh
   sudo chown 1654 data
   ```

3. Cree un archivo `Caddyfile` con su nombre de dominio:

   ```
   portal.yourchurch.org {
       reverse_proxy portal:8080
   }
   ```

4. Cree un archivo `compose.yaml` y rellene su propio nombre de dominio y los datos de correo:

   ```yaml
   services:
     portal:
       image: ghcr.io/dib0/cantibeam-portal:latest
       restart: unless-stopped
       volumes:
         - ./data:/data
       environment:
         Portal__PublicUrl: https://portal.yourchurch.org
         Portal__Operator: Your Church
         Portal__PrivacyContact: privacy@yourchurch.org
         ASPNETCORE_FORWARDEDHEADERS_ENABLED: "true"
         Smtp__Host: smtp.yourprovider.com
         Smtp__Port: "587"
         Smtp__UserName: noreply@yourchurch.org
         Smtp__Password: "your-mail-password"
         Smtp__From: "Your Church Portal <noreply@yourchurch.org>"
     caddy:
       image: caddy:2
       restart: unless-stopped
       ports:
         - "80:80"
         - "443:443"
       volumes:
         - ./Caddyfile:/etc/caddy/Caddyfile
         - caddy-data:/data
   volumes:
     caddy-data:
   ```

5. Inicie los dos contenedores:

   ```sh
   docker compose up -d
   ```

6. Abra `https://portal.yourchurch.org`. El primer inicio crea la base de datos; esto tarda unos segundos.

El portal en sí no se publica en ningún puerto del servidor: solo Caddy lo está. Manténgalo así, porque el portal
confía en las cabeceras reenviadas que recibe de Caddy (`ASPNETCORE_FORWARDEDHEADERS_ENABLED`). Si el portal fuera
accesible directamente, cualquiera podría fingir que viene de otra dirección.

## 3. Configuración

Todos los ajustes se pueden dar como variables de entorno, como en el ejemplo anterior. Dos guiones bajos separan una
sección de un ajuste: `Smtp__Host` es el ajuste `Host` de la sección `Smtp`.

| Variable de entorno | Qué hace | Valor predeterminado |
| --- | --- | --- |
| `Portal__PublicUrl` | La dirección que usan las personas, para los enlaces de los correos | se toma de la solicitud |
| `Portal__RegistrationEnabled` | `true`: cualquiera puede registrar una iglesia. `false`: solo pueden unirse las personas invitadas | `true` |
| `Portal__MaxRegistrationsPerHour` | Número máximo de registros nuevos por hora, para todos los visitantes juntos, para que un portal abierto no pueda usarse para enviar muchos correos. Además, cada dirección recibe como máximo 3 correos de cuenta al día | `20` |
| `Portal__Operator` | Quién gestiona este portal, mencionado en la declaración de privacidad | vacío |
| `Portal__PrivacyContact` | Dirección de correo para preguntas sobre privacidad, mostrada en la declaración de privacidad | vacío |
| `Portal__AdminEmail` | Su propia dirección de correo, para tener las páginas de administración en `/admin` (véase la sección 5) | vacío: sin páginas de administración |
| `Portal__AdminHost` | Un nombre de host propio para las páginas de administración, como `admin.portal.yourchurch.org` | vacío: todos los nombres de host del portal |
| `Portal__AllowPrivateAiAddresses` | `true` permite a los propietarios usar un servidor de IA en una red privada, como Ollama junto al portal. Déjelo desactivado en un portal con registro abierto | `false` |
| `Portal__MasterKey` | La clave que protege los archivos cifrados (vea la sección 6) | se genera en la carpeta de datos |
| `Portal__MaxUploadMegabytes` | El archivo más grande que se puede subir | `1024` |
| `Portal__MaxChatFileMegabytes` | El archivo más grande que los miembros pueden compartir en un chat | `25` |
| `Portal__ChatFileDays` | Días que se guarda un archivo compartido en un chat; `0` los conserva | `90` |
| `Portal__DataDirectory` | Dónde está la carpeta de datos | `/data` en Docker |
| `Database__Provider` | `Sqlite`, `MySql` o `SqlServer` | `Sqlite` |
| `Database__ConnectionString` | Cómo llegar al servidor de base de datos | un archivo en la carpeta de datos |
| `Smtp__Host`, `Smtp__Port` | El servidor de correo y su puerto | ninguno, puerto `587` |
| `Smtp__UserName`, `Smtp__Password` | La cuenta de correo | vacío |
| `Smtp__From` | El remitente, como `Portal <noreply@yourchurch.org>` | `Cantibeam Portal <portal@localhost>` |
| `Smtp__Security` | `StartTls` (puerto 587), `SslOnConnect` (puerto 465) o `None` | `StartTls` |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | `true` detrás de un proxy inverso, como Caddy o Azure | desactivado |

Después de cambiar un ajuste, reinicie el portal: `docker compose up -d`.

## 4. Correo electrónico

El portal necesita un correo que funcione: los nuevos propietarios confirman su dirección con un enlace, y las personas
reciben su invitación por correo.

- Pida a su proveedor de correo el **nombre del servidor SMTP**, el **puerto** y si usa **STARTTLS (587)** o
  **SSL/TLS (465)**.
- Use el nombre de servidor que figura en el **certificado** del servidor. El alojamiento compartido suele dar un
  nombre propio, como `shared12.provider.net`; un nombre de su propio dominio que apunte al mismo servidor se rechaza
  si el certificado no lo menciona.
- Ponga en `Smtp__From` una dirección de la misma cuenta, para que el correo no se marque como spam.

Sin `Smtp__Host`, el portal no envía correo, sino que escribe cada mensaje como un archivo en `data/mail`. Esto es
práctico para una instalación de prueba: abra el archivo `.eml` para encontrar el enlace.

**Pruébelo:** en la página de inicio de sesión, elija *¿Has olvidado tu contraseña?* e introduzca su propia dirección.
Si no llega nada, mire el registro del portal (`docker compose logs portal`) y busque una línea que empiece por
*Sending the ... e-mail failed*; la línea siguiente indica el motivo.

## 5. La primera organización

1. Abra el portal y elija *Registra tu iglesia u organización*.
2. Rellene el nombre de su iglesia, su nombre, su dirección de correo y una contraseña.
3. Abra el enlace del correo de confirmación y luego inicie sesión. Ahora usted es el **propietario**.
4. Invite a los demás en la página *Organización*.

**Un portal solo para su propia iglesia:** después de registrarse, ponga `Portal__RegistrationEnabled` en `false` y
reinicie. Nadie podrá ya registrar una organización nueva; los propietarios pueden seguir invitando a personas.

**Un portal para varias iglesias:** deje el registro activado. Cada iglesia registra su propia organización; los datos
de las organizaciones están estrictamente separados. Rellene `Portal__Operator` y `Portal__PrivacyContact`, y acuerde
con las iglesias cómo trata usted sus datos (en la UE: un contrato de encargo del tratamiento).

### Las páginas de administración

Para ayudar a las iglesias de su portal, dese las páginas de administración: ponga su propia dirección de correo en
`Portal__AdminEmail` y reinicie. Las páginas están en `/admin`, por ejemplo `https://portal.yourchurch.org/admin`. Sin
ese ajuste no existen.

1. Al arrancar, el portal envía un enlace a esa dirección. Para ello hacen falta `Portal__PublicUrl` y un servidor de
   correo que funcione; si no, abra `/admin/login` y pida allí el enlace.
2. Abra el enlace, elija una contraseña y escanee el código QR con una aplicación de autenticación en su teléfono.
   Ambas cosas son obligatorias.
3. Inicie sesión en `/admin/login` con la dirección, la contraseña y un código de la aplicación.

Lo que puede hacer allí:

- **Organizaciones**: ver cada organización con sus miembros y cuánto contiene, cambiarle el nombre, bloquearla,
  eliminarla y leer su registro de actividad. Eliminar funciona como para un propietario: todo se elimina a los 14
  días, y hasta entonces usted o un propietario pueden cancelarlo. Mientras una organización está bloqueada, sus
  miembros no pueden usar el portal, sus aplicaciones vinculadas no se sincronizan y sus enlaces compartidos están
  desactivados; no se elimina nada.
- **Cuentas**: buscar a una persona por nombre o dirección de correo, dar a la cuenta otra dirección de correo, enviar
  un enlace para elegir una nueva contraseña, desactivar la verificación en dos pasos para alguien que perdió el
  teléfono y levantar un bloqueo de inicio de sesión. Nunca ve ni establece una contraseña.
- **Direcciones de correo electrónico**: una lista de las direcciones de los propietarios, o de todos, para escribir
  sobre el propio portal.
- **Denuncias**: lo que los miembros han denunciado en el chat. Recibe un correo cuando hay una denuncia nueva; el
  correo no contiene nada de ella. Una denuncia muestra quién denunció a quién, en qué grupo, el motivo, la
  explicación y, si el miembro lo envió, el texto del mensaje. No puede abrir un chat. Actúe a través de la
  organización o la cuenta, o pida a los propietarios de la organización que quiten al miembro, y elija después
  *Marcar como gestionada*. Las denuncias gestionadas se eliminan a los 90 días, y toda denuncia al cabo de un año.
  Sin páginas de administración, las denuncias se envían por correo a los propietarios de la organización.

Conviene saber:

- El administrador no es miembro de ninguna iglesia. Las páginas no muestran programas, cantos ni archivos, y el
  inicio de sesión del administrador no abre nada más en el portal.
- Todo lo que usted cambia queda anotado en el registro de actividad de esa organización, donde sus propietarios lo
  leen como *Administrador del portal*. La persona recibe un correo cuando se cambia su dirección o se desactiva la
  verificación en dos pasos.
- ¿Perdió la contraseña o el teléfono? Elija *Enviar el enlace* en `/admin/login`. El nuevo enlace sustituye ambas
  cosas.
- Otra dirección en `Portal__AdminEmail`, y un reinicio, retira de inmediato al administrador anterior; el nuevo
  recibe un enlace.
- Una sesión termina tras una hora sin uso, y cinco intentos fallidos bloquean el inicio de sesión durante 15 minutos.
- Para más protección, ponga en `Portal__AdminHost` un nombre de host propio, como `admin.portal.yourchurch.org`, y
  haga que ese nombre apunte también al portal. Las páginas solo responden entonces en ese nombre, de modo que su
  proxy inverso o cortafuegos puede limitar quién llega a ellas.

## 6. Claves y copias de seguridad

La carpeta de datos contiene:

| Carpeta o archivo | Contenido |
| --- | --- |
| `portal.db` | La base de datos (cuando se usa SQLite) |
| `organisations/` | Los archivos de cada organización, cifrados |
| `keys/master.key` | La clave maestra que protege los archivos |
| `keys/dataprotection/` | Las claves de las cookies de inicio de sesión |
| `mail/` | El correo que no se envió (solo sin servidor SMTP) |

**Haga una copia de seguridad de toda la carpeta de datos**, por ejemplo cada noche. Con SQLite, detenga el portal un
momento o use `sqlite3 portal.db ".backup backup.db"` para obtener una copia coherente de la base de datos.

**La clave maestra** se crea en el primer inicio. Quien tenga a la vez la carpeta de datos y la clave maestra puede
leer los archivos. Para una mayor separación, guarde la clave en otro lugar:

1. Cree una clave **antes** del primer inicio: `openssl rand -base64 32`.
2. Guárdela en un gestor de contraseñas o en un almacén de secretos.
3. Pásela como `Portal__MasterKey`.

Si pierde la clave maestra, todos los archivos guardados quedan ilegibles. Cambiarla más adelante también deja
ilegibles los archivos existentes, así que decídalo antes de que se suban archivos. El portal no permite cambiar la clave maestra: es un riesgo
aceptado, así que una buena copia de seguridad de la clave importa tanto como la de los datos:

- Guarde una copia de la clave maestra **aparte** de la copia de seguridad de los datos (por ejemplo, en un gestor
  de contraseñas o una caja fuerte), para que una copia robada no se pueda leer por sí sola y un servidor perdido se
  pueda restaurar igualmente.
- Si la clave se pasa como `Portal__MasterKey`, **no** está en la carpeta de datos: una copia solo de la carpeta no
  se puede restaurar sin ella.
- Pruebe de vez en cuando una restauración, con la clave tomada de donde la guarda.

## 7. Actualización

El portal actualiza su base de datos por sí mismo al iniciarse.

```sh
docker compose pull
docker compose up -d
```

Haga antes una copia de seguridad. Imágenes:

- `ghcr.io/dib0/cantibeam-portal:latest`: la versión publicada más reciente.
- `ghcr.io/dib0/cantibeam-portal:<version>`: una versión fija, por ejemplo `2026.4`.
- `ghcr.io/dib0/cantibeam-portal:test`: la versión de desarrollo; solo para pruebas.

## 8. Otras formas de ejecutarlo

### Con MySQL o SQL Server

Para instalaciones más grandes, use un servidor de base de datos. Los archivos siguen en la carpeta de datos, así que
debe seguir montándola.

```yaml
      Database__Provider: MySql
      Database__ConnectionString: "Server=db;Database=cantibeam;User=cantibeam;Password=..."
```

```yaml
      Database__Provider: SqlServer
      Database__ConnectionString: "Server=db;Database=cantibeam;User Id=cantibeam;Password=...;TrustServerCertificate=True"
```

### Cambiar a otra base de datos

El portal puede copiar todo el contenido de su base de datos a otra, por ejemplo de SQLite a MySQL, o al revés.

1. Haga una copia de seguridad y detenga el portal.
2. Ejecute una vez la imagen del portal con el comando `copy-database`. La configuración indica dónde están los
   datos ahora; `--to` y `--to-connection` indican adónde van:

```sh
docker run --rm -v ./data:/data \
  -e Database__Provider=Sqlite \
  ghcr.io/dib0/cantibeam-portal:latest \
  copy-database --to MySql --to-connection "Server=db;Database=cantibeam;User=cantibeam;Password=..."
```

3. Cambie `Database__Provider` y `Database__ConnectionString` a la nueva base de datos e inicie el portal, con
   la misma carpeta de datos y la misma clave maestra.

La base de datos de destino debe estar vacía; sus tablas se crean automáticamente. Los archivos y las claves se
quedan en la carpeta de datos y no se copian. La base de datos anterior queda como estaba, así que puede volver
restableciendo la configuración anterior. Para copiar a SQLite, use `--to Sqlite`: la base de datos pasa a ser
`portal.db` en la carpeta de datos. Un origen distinto del de la configuración se indica con `--from` y
`--from-connection`.

### En Azure App Service

1. Cree una Web App for Containers (Linux) con la imagen `ghcr.io/dib0/cantibeam-portal:latest`.
2. Añada los ajustes como *Application settings*, además de `WEBSITES_PORT=8080` y
   `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`.
3. Monte un recurso compartido de Azure Files en `/data`.
4. Active *ARR affinity* (las páginas interactivas mantienen una conexión con una sola instancia) y *WebSockets*.
5. Use `/health` como ruta de comprobación de estado.
6. Con más de una instancia, use Azure SQL (`SqlServer`) y guarde la clave maestra en Key Vault.

### Sin Docker

Instale el entorno de ejecución ASP.NET Core 10 y luego compile y ejecute el portal:

```sh
dotnet publish src/Cantibeam.Portal -c Release -o /opt/cantibeam-portal
cd /opt/cantibeam-portal
ASPNETCORE_URLS=http://127.0.0.1:8080 Portal__DataDirectory=/var/lib/cantibeam-portal dotnet Cantibeam.Portal.dll
```

Ejecútelo como servicio (systemd en Linux, un servicio de Windows en Windows), detrás de un servidor web que ofrezca
HTTPS (Caddy, nginx, IIS), y ponga `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`.

Con nginx, deje pasar la actualización a WebSocket:

```nginx
location / {
    proxy_pass http://127.0.0.1:8080;
    proxy_http_version 1.1;
    proxy_set_header Upgrade $http_upgrade;
    proxy_set_header Connection "upgrade";
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Proto $scheme;
    client_max_body_size 1100m;
    proxy_request_buffering off;
}
```

### Varias instancias

Con MySQL o SQL Server pueden funcionar varias instancias del portal detrás de un mismo balanceador de carga, para
tener más capacidad o mantener el portal disponible durante una actualización:

- Todas las instancias usan la misma base de datos, la misma carpeta de datos (un volumen compartido) y la misma
  clave maestra.
- Active la afinidad de sesión («sticky sessions»): las páginas interactivas mantienen una conexión con una
  instancia.
- La limpieza de cada hora se ejecuta en una sola instancia a la vez, y los límites de correos de cuenta y de
  registros valen para el portal en su conjunto. No hay que configurar nada para ello.
- Los límites de intentos de inicio de sesión, del punto de tokens y de la API de las aplicaciones los cuenta cada
  instancia por separado: con tres instancias, alguien obtiene tres veces más intentos. Para mantenerlos estrictos,
  fije también el límite en el balanceador de carga o el proxy inverso, por ejemplo con nginx:

```nginx
limit_req_zone $binary_remote_addr zone=portal_strict:10m rate=20r/m;

location ~ ^/(account|oauth/token) {
    limit_req zone=portal_strict burst=10 nodelay;
    proxy_pass http://portal_instances;
    # ...the same proxy_set_header lines as above
}
```

SQLite no se puede compartir entre varias instancias: con SQLite, use una sola instancia.

## 9. Vincular las aplicaciones de Cantibeam

En cada ordenador con Cantibeam: *Herramientas > Portal...*, introduzca la dirección del portal y elija *Vincular*. Se
abre el navegador; inicie sesión y apruebe. Solo los propietarios, y los miembros a los que un propietario se lo haya
permitido, pueden vincular una aplicación. Vea la [guía del usuario](user-guide.es.md).

### Asistentes de IA (MCP)

Los propietarios pueden activar los asistentes de IA para su organización. Los miembros conectan entonces un sistema
de IA, como Claude, a `https://portal.yourchurch.org/mcp` (vea la [guía del usuario](user-guide.es.md#conectar-un-asistente-de-ia)).
No hay que instalar nada para ello, pero:

- el portal debe ser accesible por HTTPS desde Internet: servicios como Claude se conectan desde sus propios
  servidores, no desde el ordenador de la persona;
- configure `Portal__PublicUrl`, para que las direcciones que el portal da a los sistemas de IA sean correctas;
- el proxy inverso debe pasar `/mcp`, `/oauth/...` y `/.well-known/...` sin cambios (Caddy lo hace por sí mismo).

Los sistemas de IA se registran solos (OAuth Dynamic Client Registration). Los registros que ninguna conexión usa se
eliminan a los 90 días.

## 10. Solución de problemas

| Problema | Qué comprobar |
| --- | --- |
| La página no carga | `docker compose ps` y `docker compose logs`; ¿apunta el nombre de dominio al servidor?; ¿están abiertos los puertos 80 y 443? |
| *Access denied* en la carpeta de datos al iniciar | `sudo chown -R 1654 data` |
| Las páginas cargan, pero los botones no hacen nada | El proxy inverso debe dejar pasar los WebSockets (Caddy lo hace por sí mismo). |
| Los enlaces de los correos apuntan a `localhost` o `http` | Configure `Portal__PublicUrl`. |
| No llega ningún correo | Vea la sección 4. |
| Todos reciben *Demasiados intentos* | Detrás de un proxy, ponga `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`; si no, parece que todos los visitantes vienen de la dirección del proxy. |
| *Portal:MasterKey must be 32 bytes in base64* | La clave no es válida: cree una con `openssl rand -base64 32`. |
| Falla la subida de vídeos grandes | Aumente `Portal__MaxUploadMegabytes` y el límite de subida del proxy inverso (`client_max_body_size` en nginx). |
| ¿Está bien el portal? | `https://portal.yourchurch.org/health` responde `Healthy`. |
| Un sistema de IA no puede conectarse | ¿Activó un propietario los asistentes de IA? Abra `https://portal.yourchurch.org/.well-known/oauth-protected-resource`: `resource` debe ser la dirección `https://.../mcp`. Si no, configure `Portal__PublicUrl`. |
