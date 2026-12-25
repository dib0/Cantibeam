# Het Cantibeam Portaal installeren

*Talen: [English](installation.md) · Nederlands · [Deutsch](installation.de.md) · [Français](installation.fr.md) · [Español](installation.es.md)*

Deze handleiding is voor wie een Cantibeam Portaal installeert en beheert: een vrijwilliger met wat ervaring met
servers, of de IT-persoon van een kerk. Je leest hier hoe je het portaal online zet, hoe je het instelt en hoe je
het draaiende houdt. Hoe je het portaal gebruikt, staat in de [gebruikershandleiding](user-guide.nl.md).

## 1. Wat je nodig hebt

- **Een server** die bereikbaar is vanaf internet: een kleine virtuele Linux-server (1 CPU, 1 GB geheugen en een
  paar GB schijfruimte is genoeg voor een kerk), Azure App Service, of elke computer waarop Docker draait.
- **Een domeinnaam** voor het portaal, zoals `portal.yourchurch.org`, die naar die server verwijst.
- **Een e-mailaccount om mee te versturen** (SMTP): het portaal verstuurt uitnodigingen, bevestigingslinks en links
  om je wachtwoord opnieuw in te stellen. Een account zoals `noreply@yourchurch.org` bij je e-mailprovider werkt.
- **Docker** (aanbevolen), of de ASP.NET Core 10-runtime.

Het portaal bewaart alles in één **datamap**: de database, de versleutelde bestanden en de sleutels. Bedenk vooraf
waar die map komt te staan en hoe er een back-up van gemaakt wordt.

## 2. Snel aan de slag met Docker en automatische HTTPS

Deze opzet gebruikt twee containers: het portaal, en [Caddy](https://caddyserver.com), een webserver die zelf een
HTTPS-certificaat aanvraagt en vernieuwt.

1. Maak op de server een map voor het portaal en ga erin:

   ```sh
   mkdir -p /srv/cantibeam-portal/data && cd /srv/cantibeam-portal
   ```

2. Geef het portaal (dat draait als gebruiker-id 1654, niet als root) schrijfrechten op de datamap:

   ```sh
   sudo chown 1654 data
   ```

3. Maak een bestand `Caddyfile` met je domeinnaam:

   ```
   portal.yourchurch.org {
       reverse_proxy portal:8080
   }
   ```

4. Maak een bestand `compose.yaml` en vul je eigen domeinnaam en e-mailinstellingen in:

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

5. Start beide containers:

   ```sh
   docker compose up -d
   ```

6. Open `https://portal.yourchurch.org`. Bij de eerste start wordt de database aangemaakt; dat duurt een paar
   seconden.

Het portaal zelf is niet via een poort van de server bereikbaar: alleen Caddy is dat. Houd dat zo, want het portaal
vertrouwt de doorgestuurde headers die het van Caddy krijgt (`ASPNETCORE_FORWARDEDHEADERS_ENABLED`). Als het portaal
rechtstreeks bereikbaar zou zijn, kan iedereen doen alsof hij van een ander adres komt.

## 3. Instellingen

Alle instellingen kun je als omgevingsvariabelen opgeven, zoals in het voorbeeld hierboven. Twee underscores
scheiden een sectie van een instelling: `Smtp__Host` is de instelling `Host` in de sectie `Smtp`.

| Omgevingsvariabele | Wat het doet | Standaard |
| --- | --- | --- |
| `Portal__PublicUrl` | Het adres dat mensen gebruiken, voor links in e-mails | uit het verzoek gehaald |
| `Portal__RegistrationEnabled` | `true`: iedereen kan een kerk registreren. `false`: alleen uitgenodigde mensen kunnen meedoen | `true` |
| `Portal__MaxRegistrationsPerHour` | Het maximale aantal nieuwe registraties per uur, voor alle bezoekers samen, zodat een open portaal niet gebruikt kan worden om veel mail te versturen. Elk adres krijgt daarnaast hoogstens 3 accountmails per dag | `20` |
| `Portal__Operator` | Wie dit portaal beheert, genoemd in de privacyverklaring | leeg |
| `Portal__PrivacyContact` | E-mailadres voor vragen over privacy, getoond in de privacyverklaring | leeg |
| `Portal__AdminEmail` | Je eigen e-mailadres, voor de beheerpagina's op `/admin` (zie hoofdstuk 5) | leeg: geen beheerpagina's |
| `Portal__AdminHost` | Een eigen hostnaam voor de beheerpagina's, zoals `admin.portal.yourchurch.org` | leeg: elke hostnaam van het portaal |
| `Portal__AllowPrivateAiAddresses` | `true` laat eigenaren een AI-server op een privénetwerk gebruiken, zoals Ollama naast het portaal. Laat dit uit op een portaal met open registratie | `false` |
| `Portal__MasterKey` | De sleutel die de versleutelde bestanden beschermt (zie paragraaf 6) | aangemaakt in de datamap |
| `Portal__MaxUploadMegabytes` | Het grootste bestand dat geüpload kan worden | `1024` |
| `Portal__MaxChatFileMegabytes` | Het grootste bestand dat leden in een chat kunnen delen | `25` |
| `Portal__ChatFileDays` | Dagen dat een in een chat gedeeld bestand wordt bewaard; `0` bewaart ze | `90` |
| `Portal__DataDirectory` | Waar de datamap staat | `/data` in Docker |
| `Database__Provider` | `Sqlite`, `MySql` of `SqlServer` | `Sqlite` |
| `Database__ConnectionString` | Hoe de databaseserver te bereiken is | een bestand in de datamap |
| `Smtp__Host`, `Smtp__Port` | De mailserver en de poort | geen, poort `587` |
| `Smtp__UserName`, `Smtp__Password` | Het mailaccount | leeg |
| `Smtp__From` | De afzender, zoals `Portal <noreply@yourchurch.org>` | `Cantibeam Portal <portal@localhost>` |
| `Smtp__Security` | `StartTls` (poort 587), `SslOnConnect` (poort 465) of `None` | `StartTls` |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | `true` achter een reverse proxy, zoals Caddy of Azure | uit |

Start het portaal opnieuw nadat je een instelling hebt gewijzigd: `docker compose up -d`.

## 4. E-mail

Het portaal heeft werkende e-mail nodig: nieuwe eigenaren bevestigen hun adres met een link, en mensen worden per
e-mail uitgenodigd.

- Vraag je e-mailprovider naar de **naam van de SMTP-server**, de **poort** en of die **STARTTLS (587)** of
  **SSL/TLS (465)** gebruikt.
- Gebruik de servernaam die op het **certificaat** van de server staat. Bij shared hosting krijg je vaak een eigen
  naam, zoals `shared12.provider.net`; een naam van je eigen domein die naar dezelfde server verwijst, wordt
  geweigerd als het certificaat die naam niet noemt.
- Zet `Smtp__From` op een adres van hetzelfde account, zodat de mail niet als spam wordt gemarkeerd.

Zonder `Smtp__Host` verstuurt het portaal geen mail, maar schrijft het elk bericht als bestand in `data/mail`. Dat
is handig voor een testinstallatie: open het `.eml`-bestand om de link te vinden.

**Test het:** kies op de inlogpagina *Wachtwoord vergeten?* en vul je eigen adres in. Komt er niets aan, kijk dan
in het logboek van het portaal (`docker compose logs portal`) naar een regel die begint met *Sending the ... e-mail
failed*; de regel daarna vertelt waarom.

## 5. De eerste organisatie

1. Open het portaal en kies *Registreer je kerk of organisatie*.
2. Vul de naam van je kerk, je naam, je e-mailadres en een wachtwoord in.
3. Open de link in de bevestigingsmail en log daarna in. Je bent nu de **eigenaar**.
4. Nodig de anderen uit op de pagina *Organisatie*.

**Een portaal alleen voor je eigen kerk:** zet na het registreren `Portal__RegistrationEnabled` op `false` en start
opnieuw. Niemand kan dan nog een nieuwe organisatie registreren; eigenaren kunnen nog steeds mensen uitnodigen.

**Een portaal voor meerdere kerken:** laat registratie aan staan. Elke kerk registreert haar eigen organisatie; de
gegevens van organisaties zijn strikt gescheiden. Vul `Portal__Operator` en `Portal__PrivacyContact` in, en spreek
met de kerken af hoe je met hun gegevens omgaat (in de EU: een verwerkersovereenkomst).

### De beheerpagina's

Om de kerken op je portaal te helpen geef je jezelf de beheerpagina's: zet `Portal__AdminEmail` op je eigen
e-mailadres en start opnieuw. De pagina's staan op `/admin`, bijvoorbeeld `https://portal.yourchurch.org/admin`.
Zonder de instelling bestaan ze niet.

1. Bij het starten mailt het portaal dat adres een link. Daarvoor zijn `Portal__PublicUrl` en een werkende mailserver
   nodig; open anders `/admin/login` en vraag de link daar aan.
2. Open de link, kies een wachtwoord en scan de QR-code met een authenticator-app op je telefoon. Beide zijn
   verplicht.
3. Log in op `/admin/login` met het adres, het wachtwoord en een code uit de app.

Wat je daar kunt doen:

- **Organisaties**: elke organisatie zien met haar leden en hoeveel ze bevat, de naam wijzigen, de organisatie
  blokkeren of verwijderen en haar activiteitenlog lezen. Verwijderen werkt zoals bij een eigenaar: alles wordt na 14
  dagen verwijderd, en tot dan kun jij of een eigenaar het annuleren. Zolang een organisatie geblokkeerd is, kunnen
  haar leden het portaal niet gebruiken, synchroniseren haar gekoppelde apps niet en staan haar gedeelde links uit; er
  wordt niets verwijderd.
- **Accounts**: iemand zoeken op naam of e-mailadres, het account een ander e-mailadres geven, een link sturen om een
  nieuw wachtwoord te kiezen, de tweestapsverificatie uitzetten voor iemand die de telefoon kwijt is, en een
  buitensluiting opheffen. Een wachtwoord zie je nooit en stel je nooit in.
- **E-mailadressen**: een lijst met de adressen van de eigenaren, of van iedereen, om te schrijven over het portaal
  zelf.
- **Meldingen**: wat leden in de chat hebben gemeld. Je krijgt een e-mail bij een nieuwe melding; daarin staat de
  melding zelf niet. Een melding laat zien wie wie heeft gemeld, in welke groep, de reden, de toelichting en, als
  het lid die heeft meegestuurd, de tekst van het bericht. Je kunt geen chat openen. Doe wat nodig is via de
  organisatie of het account, of vraag de eigenaren van de organisatie het lid te verwijderen, en kies daarna
  *Als afgehandeld markeren*. Afgehandelde meldingen worden na 90 dagen verwijderd, elke melding na een jaar.
  Zonder beheerpagina's gaan meldingen per e-mail naar de eigenaren van de organisatie.

Goed om te weten:

- De beheerder is geen lid van een kerk. De pagina's tonen geen liturgieën, liederen of bestanden, en de inlog van de
  beheerder opent verder niets in het portaal.
- Alles wat je wijzigt komt in het activiteitenlog van die organisatie, waar de eigenaren het lezen als *Beheerder van
  het portaal*. De persoon krijgt een e-mail als het adres wordt gewijzigd of de tweestapsverificatie wordt uitgezet.
- Wachtwoord of telefoon kwijt? Kies *Link versturen* op `/admin/login`. De nieuwe link vervangt beide.
- Een ander adres in `Portal__AdminEmail`, en opnieuw starten, verwijdert de oude beheerder meteen; de nieuwe krijgt
  een link.
- Een sessie eindigt na een uur zonder gebruik, en vijf foute pogingen blokkeren het inloggen 15 minuten.
- Voor extra bescherming zet je `Portal__AdminHost` op een eigen hostnaam, zoals `admin.portal.yourchurch.org`, en
  laat je die naam ook naar het portaal wijzen. De pagina's antwoorden dan alleen op die naam, zodat je reverse proxy
  of firewall kan beperken wie erbij kan.

## 6. Sleutels en back-ups

De datamap bevat:

| Map of bestand | Inhoud |
| --- | --- |
| `portal.db` | De database (als SQLite gebruikt wordt) |
| `organisations/` | De bestanden van elke organisatie, versleuteld |
| `keys/master.key` | De hoofdsleutel die de bestanden beschermt |
| `keys/dataprotection/` | De sleutels van de inlogcookies |
| `mail/` | Mail die niet verstuurd is (alleen zonder SMTP-server) |

**Maak een back-up van de hele datamap**, bijvoorbeeld elke nacht. Met SQLite stop je het portaal even, of gebruik
je `sqlite3 portal.db ".backup backup.db"` voor een consistente kopie van de database.

**De hoofdsleutel** wordt bij de eerste start aangemaakt. Wie zowel de datamap als de hoofdsleutel heeft, kan de
bestanden lezen. Voor meer scheiding bewaar je de sleutel ergens anders:

1. Maak een sleutel **voor** de eerste start: `openssl rand -base64 32`.
2. Bewaar hem in een wachtwoordmanager of een kluis voor geheimen.
3. Geef hem op als `Portal__MasterKey`.

Raak je de hoofdsleutel kwijt, dan zijn alle opgeslagen bestanden onleesbaar. Hem later wijzigen maakt bestaande
bestanden ook onleesbaar, dus kies voordat er bestanden geüpload worden. De portal kan de hoofdsleutel niet wijzigen: dit is een
geaccepteerd risico, dus een goede back-up van de sleutel is net zo belangrijk als die van de gegevens:

- Bewaar een kopie van de hoofdsleutel **los van** de back-up van de gegevens (bijvoorbeeld in een wachtwoordkluis
  of een kluis), zodat een gestolen back-up alleen niet te lezen is en een verloren server toch te herstellen is.
- Geef je de sleutel op als `Portal__MasterKey`, dan staat hij **niet** in de gegevensmap: een back-up van alleen
  de map is zonder de sleutel niet te herstellen.
- Probeer af en toe een herstel, met de sleutel van de plek waar je hem bewaart.

## 7. Bijwerken

Het portaal werkt zijn database zelf bij wanneer het start.

```sh
docker compose pull
docker compose up -d
```

Maak eerst een back-up. Images:

- `ghcr.io/dib0/cantibeam-portal:latest`: de nieuwste release.
- `ghcr.io/dib0/cantibeam-portal:<version>`: een vaste versie, bijvoorbeeld `2026.4`.
- `ghcr.io/dib0/cantibeam-portal:test`: de ontwikkelversie; alleen om te testen.

## 8. Andere manieren om het te draaien

### Met MySQL of SQL Server

Gebruik voor grotere installaties een databaseserver. De bestanden blijven in de datamap staan, dus koppel die nog
steeds.

```yaml
      Database__Provider: MySql
      Database__ConnectionString: "Server=db;Database=cantibeam;User=cantibeam;Password=..."
```

```yaml
      Database__Provider: SqlServer
      Database__ConnectionString: "Server=db;Database=cantibeam;User Id=cantibeam;Password=...;TrustServerCertificate=True"
```

### Verhuizen naar een andere database

Het portaal kan alles uit zijn database naar een andere kopiëren, bijvoorbeeld van SQLite naar MySQL, of terug.

1. Maak een back-up en stop het portaal.
2. Start de image van het portaal één keer met de opdracht `copy-database`. De instellingen zeggen waar de
   gegevens nu staan; `--to` en `--to-connection` zeggen waar ze naartoe gaan:

```sh
docker run --rm -v ./data:/data \
  -e Database__Provider=Sqlite \
  ghcr.io/dib0/cantibeam-portal:latest \
  copy-database --to MySql --to-connection "Server=db;Database=cantibeam;User=cantibeam;Password=..."
```

3. Wijzig `Database__Provider` en `Database__ConnectionString` naar de nieuwe database en start het portaal, met
   dezelfde datamap en dezelfde hoofdsleutel.

De doeldatabase moet leeg zijn; de tabellen worden voor je aangemaakt. De bestanden en de sleutels blijven in de
datamap en worden niet gekopieerd. De oude database blijft zoals hij was, dus je kunt terug door de oude
instellingen terug te zetten. Gebruik `--to Sqlite` om naar SQLite te kopiëren: de database wordt `portal.db` in
de datamap. Een andere bron dan die uit de instellingen geef je op met `--from` en `--from-connection`.

### Op Azure App Service

1. Maak een Web App for Containers (Linux) met de image `ghcr.io/dib0/cantibeam-portal:latest`.
2. Voeg de instellingen toe als *Application settings*, plus `WEBSITES_PORT=8080` en
   `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`.
3. Koppel een Azure Files-share op `/data`.
4. Zet *ARR affinity* aan (de interactieve pagina's houden een verbinding met één instantie) en *WebSockets*.
5. Gebruik `/health` als pad voor de statuscontrole (health check).
6. Gebruik bij meer dan één instantie Azure SQL (`SqlServer`) en bewaar de hoofdsleutel in Key Vault.

### Zonder Docker

Installeer de ASP.NET Core 10-runtime, en bouw en start daarna het portaal:

```sh
dotnet publish src/Cantibeam.Portal -c Release -o /opt/cantibeam-portal
cd /opt/cantibeam-portal
ASPNETCORE_URLS=http://127.0.0.1:8080 Portal__DataDirectory=/var/lib/cantibeam-portal dotnet Cantibeam.Portal.dll
```

Draai het als service (systemd op Linux, een Windows-service op Windows), achter een webserver die voor HTTPS zorgt
(Caddy, nginx, IIS), en zet `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`.

Geef bij nginx de WebSocket-upgrade door:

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

### Meerdere instanties

Met MySQL of SQL Server kunnen meerdere instanties van de portal achter één load balancer draaien, voor meer
capaciteit of om de portal bereikbaar te houden tijdens een update:

- Elke instantie gebruikt dezelfde database, dezelfde gegevensmap (een gedeeld volume) en dezelfde hoofdsleutel.
- Zet sessie-affiniteit ("sticky sessions") aan: de interactieve pagina's houden een verbinding met één instantie.
- De opschoning van elk uur draait op één instantie tegelijk, en de limieten op account-e-mails en registraties
  gelden voor de portal als geheel. Hiervoor hoeft niets ingesteld te worden.
- De limieten op aanmeldpogingen, het token-adres en de API voor de apps telt elke instantie apart: met drie
  instanties krijgt iemand drie keer zoveel pogingen. Wil je ze strikt houden, stel de limiet dan ook in de load
  balancer of reverse proxy in, bijvoorbeeld met nginx:

```nginx
limit_req_zone $binary_remote_addr zone=portal_strict:10m rate=20r/m;

location ~ ^/(account|oauth/token) {
    limit_req zone=portal_strict burst=10 nodelay;
    proxy_pass http://portal_instances;
    # ...the same proxy_set_header lines as above
}
```

SQLite kan niet door meerdere instanties gedeeld worden: draai met SQLite één instantie.

## 9. De Cantibeam-apps koppelen

Op elke computer met Cantibeam: *Extra > Portaal...*, vul het adres van het portaal in en kies *Koppelen*. De
browser opent; log in en geef toestemming. Alleen eigenaren, en leden die een eigenaar daarvoor toestemming heeft
gegeven, kunnen een app koppelen. Zie de [gebruikershandleiding](user-guide.nl.md).

### AI-assistenten (MCP)

Eigenaren kunnen AI-assistenten aanzetten voor hun organisatie. Leden koppelen dan een AI-systeem, zoals Claude,
aan `https://portal.yourchurch.org/mcp` (zie de [gebruikershandleiding](user-guide.nl.md#een-ai-assistent-koppelen)).
Je hoeft hiervoor niets te installeren, maar:

- het portaal moet via HTTPS vanaf internet bereikbaar zijn: diensten zoals Claude maken verbinding vanaf hun eigen
  servers, niet vanaf de computer van de gebruiker;
- stel `Portal__PublicUrl` in, zodat de adressen die het portaal aan AI-systemen geeft kloppen;
- de reverse proxy moet `/mcp`, `/oauth/...` en `/.well-known/...` ongewijzigd doorgeven (Caddy doet dat vanzelf).

AI-systemen registreren zichzelf (OAuth dynamic client registration). Registraties die door geen koppeling worden
gebruikt, worden na 90 dagen verwijderd.

## 10. Problemen oplossen

| Probleem | Wat je controleert |
| --- | --- |
| De pagina laadt niet | `docker compose ps` en `docker compose logs`; verwijst de domeinnaam naar de server; staan poorten 80 en 443 open? |
| *Access denied* op de datamap bij het starten | `sudo chown -R 1654 data` |
| Pagina's laden, maar knoppen doen niets | De reverse proxy moet WebSockets doorgeven (Caddy doet dat vanzelf). |
| Links in e-mails verwijzen naar `localhost` of `http` | Stel `Portal__PublicUrl` in. |
| Er komt geen e-mail aan | Zie paragraaf 4. |
| Iedereen krijgt *Te veel pogingen* | Zet achter een proxy `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`, anders lijken alle bezoekers van het adres van de proxy te komen. |
| *Portal:MasterKey must be 32 bytes in base64* | De sleutel is geen geldige sleutel: maak er een met `openssl rand -base64 32`. |
| Uploads van grote video's mislukken | Verhoog `Portal__MaxUploadMegabytes`, en de uploadlimiet van de reverse proxy (`client_max_body_size` voor nginx). |
| Is het portaal gezond? | `https://portal.yourchurch.org/health` antwoordt `Healthy`. |
| Een AI-systeem kan niet koppelen | Heeft een eigenaar AI-assistenten aangezet? Open `https://portal.yourchurch.org/.well-known/oauth-protected-resource`: `resource` moet het adres `https://.../mcp` zijn. Zo niet, stel dan `Portal__PublicUrl` in. |
