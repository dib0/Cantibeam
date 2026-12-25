# Das Cantibeam-Portal installieren

*Sprachen: [English](installation.md) · [Nederlands](installation.nl.md) · Deutsch · [Français](installation.fr.md) · [Español](installation.es.md)*

Diese Anleitung richtet sich an die Person, die ein Cantibeam-Portal installiert und betreut: eine ehrenamtliche
Person mit etwas Erfahrung mit Servern oder die IT-Verantwortliche einer Gemeinde. Sie erklärt, wie Sie das Portal
online bringen, einrichten und am Laufen halten. Wie man das Portal benutzt, steht im
[Benutzerhandbuch](user-guide.de.md).

## 1. Was Sie brauchen

- **Einen Server**, der aus dem Internet erreichbar ist: einen kleinen virtuellen Linux-Server (1 CPU, 1 GB
  Arbeitsspeicher und ein paar GB Speicherplatz reichen für eine Gemeinde), Azure App Service oder einen beliebigen
  Computer, auf dem Docker läuft.
- **Einen Domainnamen** für das Portal, zum Beispiel `portal.yourchurch.org`, der auf diesen Server zeigt.
- **Ein E-Mail-Konto zum Versenden** (SMTP): Das Portal verschickt Einladungen, Bestätigungslinks und Links zum
  Zurücksetzen des Passworts. Ein Konto wie `noreply@yourchurch.org` bei Ihrem E-Mail-Anbieter genügt.
- **Docker** (empfohlen) oder die ASP.NET Core 10 Runtime.

Das Portal speichert alles in einem **Datenordner**: die Datenbank, die verschlüsselten Dateien und die Schlüssel.
Überlegen Sie vorher, wo dieser Ordner liegt und wie er gesichert wird.

## 2. Schnellstart mit Docker und automatischem HTTPS

Diese Einrichtung verwendet zwei Container: das Portal und [Caddy](https://caddyserver.com), einen Webserver, der
selbstständig ein HTTPS-Zertifikat besorgt und erneuert.

1. Legen Sie auf dem Server einen Ordner für das Portal an und wechseln Sie hinein:

   ```sh
   mkdir -p /srv/cantibeam-portal/data && cd /srv/cantibeam-portal
   ```

2. Erlauben Sie dem Portal (es läuft als Benutzer-ID 1654, nicht als root), in den Datenordner zu schreiben:

   ```sh
   sudo chown 1654 data
   ```

3. Erstellen Sie eine Datei `Caddyfile` mit Ihrem Domainnamen:

   ```
   portal.yourchurch.org {
       reverse_proxy portal:8080
   }
   ```

4. Erstellen Sie eine Datei `compose.yaml` und tragen Sie Ihren eigenen Domainnamen und Ihre E-Mail-Einstellungen
   ein:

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

5. Starten Sie beide Container:

   ```sh
   docker compose up -d
   ```

6. Öffnen Sie `https://portal.yourchurch.org`. Beim ersten Start wird die Datenbank angelegt; das dauert ein paar
   Sekunden.

Das Portal selbst ist nicht über einen Port des Servers erreichbar, nur Caddy. Lassen Sie es so, denn das Portal
vertraut den weitergeleiteten Headern, die es von Caddy bekommt (`ASPNETCORE_FORWARDEDHEADERS_ENABLED`). Wäre das
Portal direkt erreichbar, könnte jeder vorgeben, von einer anderen Adresse zu kommen.

## 3. Einstellungen

Alle Einstellungen lassen sich als Umgebungsvariablen angeben, wie im Beispiel oben. Zwei Unterstriche trennen
einen Abschnitt von einer Einstellung: `Smtp__Host` ist die Einstellung `Host` im Abschnitt `Smtp`.

| Umgebungsvariable | Was sie bewirkt | Standard |
| --- | --- | --- |
| `Portal__PublicUrl` | Die Adresse, die die Leute verwenden, für Links in E-Mails | aus der Anfrage übernommen |
| `Portal__RegistrationEnabled` | `true`: Jeder kann eine Gemeinde registrieren. `false`: Nur eingeladene Personen können beitreten | `true` |
| `Portal__MaxRegistrationsPerHour` | Höchstzahl neuer Registrierungen pro Stunde, für alle Besucher zusammen, damit ein offenes Portal nicht zum Versand vieler E-Mails missbraucht werden kann. Jede Adresse erhält außerdem höchstens 3 Konto-E-Mails pro Tag | `20` |
| `Portal__Operator` | Wer dieses Portal betreibt, genannt in der Datenschutzerklärung | leer |
| `Portal__PrivacyContact` | E-Mail-Adresse für Fragen zum Datenschutz, angezeigt in der Datenschutzerklärung | leer |
| `Portal__AdminEmail` | Ihre eigene E-Mail-Adresse, für die Verwaltungsseiten unter `/admin` (siehe Abschnitt 5) | leer: keine Verwaltungsseiten |
| `Portal__AdminHost` | Ein eigener Hostname für die Verwaltungsseiten, etwa `admin.portal.yourchurch.org` | leer: jeder Hostname des Portals |
| `Portal__AllowPrivateAiAddresses` | `true` erlaubt Inhabern einen KI-Server in einem privaten Netzwerk, etwa Ollama neben dem Portal. Bei offener Registrierung ausgeschaltet lassen | `false` |
| `Portal__MasterKey` | Der Schlüssel, der die verschlüsselten Dateien schützt (siehe Abschnitt 6) | im Datenordner erzeugt |
| `Portal__MaxUploadMegabytes` | Die größte Datei, die hochgeladen werden kann | `1024` |
| `Portal__MaxChatFileMegabytes` | Die größte Datei, die Mitglieder in einem Chat teilen können | `25` |
| `Portal__ChatFileDays` | Tage, die eine im Chat geteilte Datei aufbewahrt wird; `0` behält sie | `90` |
| `Portal__DataDirectory` | Wo der Datenordner liegt | `/data` in Docker |
| `Database__Provider` | `Sqlite`, `MySql` oder `SqlServer` | `Sqlite` |
| `Database__ConnectionString` | Wie der Datenbankserver erreicht wird | eine Datei im Datenordner |
| `Smtp__Host`, `Smtp__Port` | Der Mailserver und sein Port | keiner, Port `587` |
| `Smtp__UserName`, `Smtp__Password` | Das Mailkonto | leer |
| `Smtp__From` | Der Absender, zum Beispiel `Portal <noreply@yourchurch.org>` | `Cantibeam Portal <portal@localhost>` |
| `Smtp__Security` | `StartTls` (Port 587), `SslOnConnect` (Port 465) oder `None` | `StartTls` |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | `true` hinter einem Reverse Proxy, etwa Caddy oder Azure | aus |

Starten Sie das Portal nach dem Ändern einer Einstellung neu: `docker compose up -d`.

## 4. E-Mail

Das Portal braucht funktionierende E-Mail: Neue Eigentümer bestätigen ihre Adresse über einen Link, und Personen
werden per E-Mail eingeladen.

- Fragen Sie Ihren E-Mail-Anbieter nach dem **Namen des SMTP-Servers**, dem **Port** und ob er **STARTTLS (587)**
  oder **SSL/TLS (465)** verwendet.
- Verwenden Sie den Servernamen, der im **Zertifikat** des Servers steht. Beim Shared Hosting gibt es oft einen
  eigenen Namen, zum Beispiel `shared12.provider.net`; ein Name Ihrer eigenen Domain, der auf denselben Server zeigt,
  wird abgelehnt, wenn das Zertifikat ihn nicht enthält.
- Setzen Sie `Smtp__From` auf eine Adresse desselben Kontos, damit die Mail nicht als Spam markiert wird.

Ohne `Smtp__Host` verschickt das Portal keine Mails, sondern schreibt jede Nachricht als Datei in `data/mail`. Das
ist praktisch für eine Testinstallation: Öffnen Sie die `.eml`-Datei, um den Link zu finden.

**Testen Sie es:** Wählen Sie auf der Anmeldeseite *Passwort vergessen?* und geben Sie Ihre eigene Adresse ein. Kommt
nichts an, suchen Sie im Log des Portals (`docker compose logs portal`) nach einer Zeile, die mit *Sending the ...
e-mail failed* beginnt; die Zeile danach nennt den Grund.

## 5. Die erste Organisation

1. Öffnen Sie das Portal und wählen Sie *Registriere deine Gemeinde oder Organisation*.
2. Geben Sie den Namen Ihrer Gemeinde, Ihren Namen, Ihre E-Mail-Adresse und ein Passwort ein.
3. Öffnen Sie den Link in der Bestätigungs-E-Mail und melden Sie sich dann an. Sie sind jetzt der **Eigentümer**.
4. Laden Sie die anderen auf der Seite *Organisation* ein.

**Ein Portal nur für Ihre eigene Gemeinde:** Setzen Sie nach der Registrierung `Portal__RegistrationEnabled` auf
`false` und starten Sie neu. Danach kann niemand mehr eine neue Organisation registrieren; Eigentümer können
weiterhin Personen einladen.

**Ein Portal für mehrere Gemeinden:** Lassen Sie die Registrierung eingeschaltet. Jede Gemeinde registriert ihre
eigene Organisation; die Daten der Organisationen sind strikt getrennt. Füllen Sie `Portal__Operator` und
`Portal__PrivacyContact` aus und vereinbaren Sie mit den Gemeinden, wie Sie mit ihren Daten umgehen (in der EU: ein
Auftragsverarbeitungsvertrag).

### Die Verwaltungsseiten

Um den Gemeinden auf Ihrem Portal zu helfen, geben Sie sich die Verwaltungsseiten: Setzen Sie `Portal__AdminEmail` auf
Ihre eigene E-Mail-Adresse und starten Sie neu. Die Seiten liegen unter `/admin`, zum Beispiel
`https://portal.yourchurch.org/admin`. Ohne die Einstellung gibt es sie nicht.

1. Beim Start sendet das Portal dieser Adresse einen Link. Dafür braucht es `Portal__PublicUrl` und einen
   funktionierenden Mailserver; öffnen Sie sonst `/admin/login` und fordern Sie den Link dort an.
2. Öffnen Sie den Link, wählen Sie ein Passwort und scannen Sie den QR-Code mit einer Authenticator-App auf Ihrem
   Handy. Beides ist Pflicht.
3. Melden Sie sich unter `/admin/login` mit der Adresse, dem Passwort und einem Code aus der App an.

Was Sie dort tun können:

- **Organisationen**: jede Organisation mit ihren Mitgliedern und ihrem Umfang sehen, sie umbenennen, sperren, löschen
  und ihr Aktivitätsprotokoll lesen. Löschen funktioniert wie bei einem Inhaber: Nach 14 Tagen wird alles entfernt,
  bis dahin können Sie oder ein Inhaber es abbrechen. Solange eine Organisation gesperrt ist, können ihre Mitglieder
  das Portal nicht nutzen, ihre verknüpften Apps synchronisieren nicht und ihre geteilten Links sind aus; es wird
  nichts gelöscht.
- **Konten**: eine Person nach Name oder E-Mail-Adresse suchen, dem Konto eine andere E-Mail-Adresse geben, einen Link
  zum Wählen eines neuen Passworts senden, die Zwei-Schritt-Verifizierung für jemanden ausschalten, der sein Handy
  verloren hat, und eine Sperre nach Fehlversuchen aufheben. Ein Passwort sehen oder setzen Sie nie.
- **E-Mail-Adressen**: eine Liste der Adressen der Inhaber oder aller, um über das Portal selbst zu schreiben.
- **Meldungen**: was Mitglieder im Chat gemeldet haben. Sie erhalten eine E-Mail, wenn es eine neue Meldung gibt;
  die E-Mail enthält die Meldung selbst nicht. Eine Meldung zeigt, wer wen gemeldet hat, in welcher Gruppe, den
  Grund, die Erläuterung und, wenn das Mitglied ihn mitgeschickt hat, den Text der Nachricht. Sie können keinen
  Chat öffnen. Handeln Sie über die Organisation oder das Konto, oder bitten Sie die Inhaber der Organisation, das
  Mitglied zu entfernen, und wählen Sie dann *Als erledigt markieren*. Erledigte Meldungen werden nach 90 Tagen
  gelöscht, jede Meldung nach einem Jahr. Ohne Verwaltungsseiten gehen Meldungen per E-Mail an die Inhaber der
  Organisation.

Gut zu wissen:

- Der Administrator ist kein Mitglied einer Gemeinde. Die Seiten zeigen keine Abläufe, Lieder oder Dateien, und die
  Anmeldung des Administrators öffnet sonst nichts im Portal.
- Alles, was Sie ändern, steht im Aktivitätsprotokoll dieser Organisation, wo es ihre Inhaber als *Administrator des
  Portals* lesen. Die Person erhält eine E-Mail, wenn ihre Adresse geändert oder die Zwei-Schritt-Verifizierung
  ausgeschaltet wird.
- Passwort oder Handy verloren? Wählen Sie *Link senden* unter `/admin/login`. Der neue Link ersetzt beides.
- Eine andere Adresse in `Portal__AdminEmail` und ein Neustart entfernen den alten Administrator sofort; der neue
  erhält einen Link.
- Eine Sitzung endet nach einer Stunde ohne Nutzung, und fünf falsche Versuche sperren die Anmeldung für 15 Minuten.
- Für zusätzlichen Schutz setzen Sie `Portal__AdminHost` auf einen eigenen Hostnamen, etwa
  `admin.portal.yourchurch.org`, und lassen diesen Namen ebenfalls auf das Portal zeigen. Die Seiten antworten dann
  nur unter diesem Namen, sodass Ihr Reverse-Proxy oder Ihre Firewall begrenzen kann, wer sie erreicht.

## 6. Schlüssel und Sicherungen

Der Datenordner enthält:

| Ordner oder Datei | Inhalt |
| --- | --- |
| `portal.db` | Die Datenbank (wenn SQLite verwendet wird) |
| `organisations/` | Die Dateien jeder Organisation, verschlüsselt |
| `keys/master.key` | Der Hauptschlüssel, der die Dateien schützt |
| `keys/dataprotection/` | Die Schlüssel der Anmelde-Cookies |
| `mail/` | Nicht versendete Mails (nur ohne SMTP-Server) |

**Sichern Sie den gesamten Datenordner**, zum Beispiel jede Nacht. Bei SQLite halten Sie das Portal kurz an oder
verwenden `sqlite3 portal.db ".backup backup.db"` für eine konsistente Kopie der Datenbank.

**Der Hauptschlüssel** wird beim ersten Start erzeugt. Wer sowohl den Datenordner als auch den Hauptschlüssel hat,
kann die Dateien lesen. Für eine stärkere Trennung bewahren Sie den Schlüssel an einem anderen Ort auf:

1. Erzeugen Sie einen Schlüssel **vor** dem ersten Start: `openssl rand -base64 32`.
2. Speichern Sie ihn in einem Passwortmanager oder einem Secret Store.
3. Übergeben Sie ihn als `Portal__MasterKey`.

Geht der Hauptschlüssel verloren, sind alle gespeicherten Dateien unlesbar. Auch ein späteres Ändern macht
vorhandene Dateien unlesbar; entscheiden Sie sich also, bevor Dateien hochgeladen werden. Das Portal kann den Hauptschlüssel nicht ändern:
Dies ist ein akzeptiertes Risiko, daher ist eine gute Sicherung des Schlüssels so wichtig wie die der Daten:

- Bewahren Sie eine Kopie des Hauptschlüssels **getrennt von** der Datensicherung auf (zum Beispiel in einem
  Passwortmanager oder einem Tresor), damit eine gestohlene Sicherung allein nicht lesbar ist und ein verlorener
  Server trotzdem wiederhergestellt werden kann.
- Wird der Schlüssel als `Portal__MasterKey` übergeben, liegt er **nicht** im Datenordner: Eine Sicherung nur des
  Ordners lässt sich ohne ihn nicht wiederherstellen.
- Testen Sie ab und zu eine Wiederherstellung, mit dem Schlüssel von dem Ort, an dem Sie ihn aufbewahren.

## 7. Aktualisieren

Das Portal aktualisiert seine Datenbank beim Start selbst.

```sh
docker compose pull
docker compose up -d
```

Erstellen Sie vorher eine Sicherung. Images:

- `ghcr.io/dib0/cantibeam-portal:latest`: die neueste Version.
- `ghcr.io/dib0/cantibeam-portal:<version>`: eine feste Version, zum Beispiel `2026.4`.
- `ghcr.io/dib0/cantibeam-portal:test`: die Entwicklungsversion; nur zum Testen.

## 8. Andere Betriebsarten

### Mit MySQL oder SQL Server

Für größere Installationen verwenden Sie einen Datenbankserver. Die Dateien bleiben im Datenordner, binden Sie ihn
also weiterhin ein.

```yaml
      Database__Provider: MySql
      Database__ConnectionString: "Server=db;Database=cantibeam;User=cantibeam;Password=..."
```

```yaml
      Database__Provider: SqlServer
      Database__ConnectionString: "Server=db;Database=cantibeam;User Id=cantibeam;Password=...;TrustServerCertificate=True"
```

### Umzug auf eine andere Datenbank

Das Portal kann alles aus seiner Datenbank in eine andere kopieren, zum Beispiel von SQLite nach MySQL oder
zurück.

1. Erstellen Sie eine Sicherung und stoppen Sie das Portal.
2. Starten Sie das Image des Portals einmal mit dem Befehl `copy-database`. Die Einstellungen sagen, wo die Daten
   jetzt liegen; `--to` und `--to-connection` sagen, wohin sie kommen:

```sh
docker run --rm -v ./data:/data \
  -e Database__Provider=Sqlite \
  ghcr.io/dib0/cantibeam-portal:latest \
  copy-database --to MySql --to-connection "Server=db;Database=cantibeam;User=cantibeam;Password=..."
```

3. Ändern Sie `Database__Provider` und `Database__ConnectionString` auf die neue Datenbank und starten Sie das
   Portal, mit demselben Datenordner und demselben Hauptschlüssel.

Die Zieldatenbank muss leer sein; die Tabellen werden für Sie angelegt. Die Dateien und die Schlüssel bleiben im
Datenordner und werden nicht kopiert. Die alte Datenbank bleibt, wie sie war: Mit den alten Einstellungen kommen
Sie zurück. Mit `--to Sqlite` kopieren Sie nach SQLite: Die Datenbank wird `portal.db` im Datenordner. Eine
andere Quelle als die aus den Einstellungen geben Sie mit `--from` und `--from-connection` an.

### Auf Azure App Service

1. Erstellen Sie eine Web App for Containers (Linux) mit dem Image `ghcr.io/dib0/cantibeam-portal:latest`.
2. Fügen Sie die Einstellungen als *Application settings* hinzu, dazu `WEBSITES_PORT=8080` und
   `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`.
3. Binden Sie eine Azure-Files-Freigabe unter `/data` ein.
4. Schalten Sie *ARR affinity* (die interaktiven Seiten halten eine Verbindung zu einer Instanz) und *WebSockets*
   ein.
5. Verwenden Sie `/health` als Pfad für die Integritätsprüfung.
6. Bei mehr als einer Instanz verwenden Sie Azure SQL (`SqlServer`) und bewahren den Hauptschlüssel in Key Vault
   auf.

### Ohne Docker

Installieren Sie die ASP.NET Core 10 Runtime, bauen Sie dann das Portal und starten Sie es:

```sh
dotnet publish src/Cantibeam.Portal -c Release -o /opt/cantibeam-portal
cd /opt/cantibeam-portal
ASPNETCORE_URLS=http://127.0.0.1:8080 Portal__DataDirectory=/var/lib/cantibeam-portal dotnet Cantibeam.Portal.dll
```

Betreiben Sie es als Dienst (systemd unter Linux, ein Windows-Dienst unter Windows) hinter einem Webserver, der
HTTPS bereitstellt (Caddy, nginx, IIS), und setzen Sie `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`.

Bei nginx leiten Sie das WebSocket-Upgrade weiter:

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

### Mehrere Instanzen

Mit MySQL oder SQL Server können mehrere Instanzen des Portals hinter einem Load Balancer laufen, für mehr
Kapazität oder damit das Portal während eines Updates erreichbar bleibt:

- Jede Instanz verwendet dieselbe Datenbank, denselben Datenordner (ein gemeinsames Volume) und denselben
  Hauptschlüssel.
- Schalten Sie die Sitzungsaffinität („Sticky Sessions“) ein: Die interaktiven Seiten halten eine Verbindung zu
  einer Instanz.
- Die stündliche Bereinigung läuft jeweils auf einer Instanz, und die Grenzen für Konto-E-Mails und Registrierungen
  gelten für das Portal als Ganzes. Dafür muss nichts eingerichtet werden.
- Die Grenzen für Anmeldeversuche, den Token-Endpunkt und die App-API zählt jede Instanz für sich: Bei drei
  Instanzen bekommt jemand dreimal so viele Versuche. Um sie streng zu halten, setzen Sie die Grenze zusätzlich im
  Load Balancer oder Reverse Proxy, zum Beispiel mit nginx:

```nginx
limit_req_zone $binary_remote_addr zone=portal_strict:10m rate=20r/m;

location ~ ^/(account|oauth/token) {
    limit_req zone=portal_strict burst=10 nodelay;
    proxy_pass http://portal_instances;
    # ...the same proxy_set_header lines as above
}
```

SQLite kann nicht von mehreren Instanzen geteilt werden: Betreiben Sie mit SQLite eine Instanz.

## 9. Die Cantibeam-Apps verbinden

Auf jedem Computer mit Cantibeam: *Extras > Portal...*, geben Sie die Adresse des Portals ein und wählen Sie
*Verbinden*. Der Browser öffnet sich; melden Sie sich an und stimmen Sie zu. Nur Eigentümer und Mitglieder, denen
ein Eigentümer es erlaubt hat, können eine App verbinden. Siehe das [Benutzerhandbuch](user-guide.de.md).

### KI-Assistenten (MCP)

Inhaber können KI-Assistenten für ihre Organisation einschalten. Mitglieder verbinden dann ein KI-System wie Claude
mit `https://portal.yourchurch.org/mcp` (siehe das [Benutzerhandbuch](user-guide.de.md#einen-ki-assistenten-verbinden)).
Dafür muss nichts installiert werden, aber:

- das Portal muss über HTTPS aus dem Internet erreichbar sein: Dienste wie Claude verbinden sich von ihren eigenen
  Servern aus, nicht vom Computer der Person;
- setzen Sie `Portal__PublicUrl`, damit die Adressen stimmen, die das Portal KI-Systemen nennt;
- der Reverse Proxy muss `/mcp`, `/oauth/...` und `/.well-known/...` unverändert weitergeben (Caddy tut das von
  selbst).

KI-Systeme registrieren sich selbst (OAuth Dynamic Client Registration). Registrierungen, die keine Verbindung
nutzt, werden nach 90 Tagen entfernt.

## 10. Fehlerbehebung

| Problem | Was Sie prüfen sollten |
| --- | --- |
| Die Seite lädt nicht | `docker compose ps` und `docker compose logs`; zeigt der Domainname auf den Server; sind die Ports 80 und 443 offen? |
| *Access denied* beim Datenordner beim Start | `sudo chown -R 1654 data` |
| Seiten laden, aber Schaltflächen tun nichts | Der Reverse Proxy muss WebSockets weiterleiten (Caddy macht das von selbst). |
| Links in E-Mails zeigen auf `localhost` oder `http` | Setzen Sie `Portal__PublicUrl`. |
| Es kommt keine E-Mail an | Siehe Abschnitt 4. |
| Alle erhalten *Zu viele Versuche* | Setzen Sie hinter einem Proxy `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`, sonst scheinen alle Besucher von der Adresse des Proxys zu kommen. |
| *Portal:MasterKey must be 32 bytes in base64* | Der Schlüssel ist ungültig: Erzeugen Sie einen mit `openssl rand -base64 32`. |
| Uploads großer Videos schlagen fehl | Erhöhen Sie `Portal__MaxUploadMegabytes` und das Upload-Limit des Reverse Proxys (`client_max_body_size` bei nginx). |
| Ist das Portal in Ordnung? | `https://portal.yourchurch.org/health` antwortet `Healthy`. |
| Ein KI-System kann sich nicht verbinden | Hat ein Inhaber KI-Assistenten eingeschaltet? Öffnen Sie `https://portal.yourchurch.org/.well-known/oauth-protected-resource`: `resource` muss die Adresse `https://.../mcp` sein. Wenn nicht, setzen Sie `Portal__PublicUrl`. |
