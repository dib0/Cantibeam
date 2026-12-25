# Installer le Cantibeam Portal

*Langues : [English](installation.md) · [Nederlands](installation.nl.md) · [Deutsch](installation.de.md) · Français · [Español](installation.es.md)*

Ce guide s'adresse à la personne qui installe et entretient un Cantibeam Portal : un bénévole qui a un peu
d'expérience avec les serveurs, ou le responsable informatique d'une église. Il explique comment mettre le portail
en ligne, comment le configurer et comment le faire fonctionner dans la durée. L'utilisation du portail est
expliquée dans le [guide de l'utilisateur](user-guide.fr.md).

## 1. Ce dont vous avez besoin

- **Un serveur** accessible depuis internet : un petit serveur virtuel Linux (1 CPU, 1 Go de mémoire et quelques
  Go d'espace disque suffisent pour une église), Azure App Service, ou tout ordinateur capable de faire tourner Docker.
- **Un nom de domaine** pour le portail, par exemple `portal.yourchurch.org`, qui pointe vers ce serveur.
- **Un compte de messagerie pour l'envoi** (SMTP) : le portail envoie des invitations, des liens de confirmation et
  des liens de réinitialisation du mot de passe. Un compte comme `noreply@yourchurch.org` chez votre fournisseur de
  messagerie convient.
- **Docker** (recommandé), ou le runtime ASP.NET Core 10.

Le portail enregistre tout dans un seul **dossier de données** : la base de données, les fichiers chiffrés et les
clés. Prévoyez où ce dossier se trouvera et comment il sera sauvegardé.

## 2. Démarrage rapide avec Docker et HTTPS automatique

Cette installation utilise deux conteneurs : le portail, et [Caddy](https://caddyserver.com), un serveur web qui
obtient et renouvelle lui-même un certificat HTTPS.

1. Créez un dossier pour le portail sur le serveur et placez-vous dedans :

   ```sh
   mkdir -p /srv/cantibeam-portal/data && cd /srv/cantibeam-portal
   ```

2. Autorisez le portail (qui tourne avec l'identifiant utilisateur 1654, pas en root) à écrire dans le dossier de
   données :

   ```sh
   sudo chown 1654 data
   ```

3. Créez un fichier `Caddyfile` avec votre nom de domaine :

   ```
   portal.yourchurch.org {
       reverse_proxy portal:8080
   }
   ```

4. Créez un fichier `compose.yaml`, et indiquez votre propre nom de domaine et vos paramètres de messagerie :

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

5. Démarrez les deux conteneurs :

   ```sh
   docker compose up -d
   ```

6. Ouvrez `https://portal.yourchurch.org`. Le premier démarrage crée la base de données ; cela prend quelques
   secondes.

Le portail lui-même n'est pas publié sur un port du serveur : seul Caddy l'est. Gardez cette configuration, car le
portail fait confiance aux en-têtes transmis qu'il reçoit de Caddy (`ASPNETCORE_FORWARDEDHEADERS_ENABLED`). Si le
portail était accessible directement, n'importe qui pourrait se faire passer pour une autre adresse.

## 3. Paramètres

Tous les paramètres peuvent être indiqués sous forme de variables d'environnement, comme dans l'exemple ci-dessus.
Deux tirets bas séparent une section d'un paramètre : `Smtp__Host` est le paramètre `Host` de la section `Smtp`.

| Variable d'environnement | Rôle | Valeur par défaut |
| --- | --- | --- |
| `Portal__PublicUrl` | L'adresse utilisée par les gens, pour les liens dans les e-mails | déduite de la requête |
| `Portal__RegistrationEnabled` | `true` : tout le monde peut inscrire une église. `false` : seules les personnes invitées peuvent rejoindre le portail | `true` |
| `Portal__MaxRegistrationsPerHour` | Nombre maximal de nouvelles inscriptions par heure, pour tous les visiteurs ensemble, afin qu'un portail ouvert ne puisse pas servir à envoyer de nombreux e-mails. Chaque adresse reçoit en outre au plus 3 e-mails de compte par jour | `20` |
| `Portal__Operator` | Qui gère ce portail, nommé dans la déclaration de confidentialité | vide |
| `Portal__PrivacyContact` | Adresse e-mail pour les questions de confidentialité, affichée dans la déclaration de confidentialité | vide |
| `Portal__AdminEmail` | Votre propre adresse e-mail, pour obtenir les pages d'administration sous `/admin` (voir la section 5) | vide : pas de pages d'administration |
| `Portal__AdminHost` | Un nom d'hôte propre aux pages d'administration, par exemple `admin.portal.yourchurch.org` | vide : tous les noms d'hôte du portail |
| `Portal__AllowPrivateAiAddresses` | `true` permet aux propriétaires d'utiliser un serveur d'IA sur un réseau privé, comme Ollama à côté du portail. À laisser désactivé sur un portail ouvert à l'inscription | `false` |
| `Portal__MasterKey` | La clé qui protège les fichiers chiffrés (voir la section 6) | générée dans le dossier de données |
| `Portal__MaxUploadMegabytes` | La taille maximale d'un fichier envoyé | `1024` |
| `Portal__MaxChatFileMegabytes` | La taille maximale d'un fichier partagé dans une discussion | `25` |
| `Portal__ChatFileDays` | Jours de conservation d'un fichier partagé dans une discussion ; `0` les conserve | `90` |
| `Portal__DataDirectory` | L'emplacement du dossier de données | `/data` dans Docker |
| `Database__Provider` | `Sqlite`, `MySql` ou `SqlServer` | `Sqlite` |
| `Database__ConnectionString` | Comment joindre le serveur de base de données | un fichier dans le dossier de données |
| `Smtp__Host`, `Smtp__Port` | Le serveur de messagerie et son port | aucun, port `587` |
| `Smtp__UserName`, `Smtp__Password` | Le compte de messagerie | vide |
| `Smtp__From` | L'expéditeur, par exemple `Portal <noreply@yourchurch.org>` | `Cantibeam Portal <portal@localhost>` |
| `Smtp__Security` | `StartTls` (port 587), `SslOnConnect` (port 465) ou `None` | `StartTls` |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | `true` derrière un proxy inverse, comme Caddy ou Azure | désactivé |

Après avoir modifié un paramètre, redémarrez le portail : `docker compose up -d`.

## 4. E-mail

Le portail a besoin d'une messagerie qui fonctionne : les nouveaux propriétaires confirment leur adresse par un
lien, et les personnes sont invitées par e-mail.

- Demandez à votre fournisseur de messagerie le **nom du serveur SMTP**, le **port** et s'il utilise **STARTTLS (587)**
  ou **SSL/TLS (465)**.
- Utilisez le nom de serveur qui figure sur le **certificat** du serveur. Un hébergement mutualisé donne souvent un
  nom qui lui est propre, comme `shared12.provider.net` ; un nom de votre propre domaine qui pointe vers le même
  serveur est refusé si le certificat ne le mentionne pas.
- Indiquez dans `Smtp__From` une adresse du même compte, pour que le message ne soit pas classé comme spam.

Sans `Smtp__Host`, le portail n'envoie pas de messages mais écrit chaque message sous forme de fichier dans
`data/mail`. C'est pratique pour une installation de test : ouvrez le fichier `.eml` pour trouver le lien.

**Pour tester :** sur la page de connexion, choisissez *Mot de passe oublié ?* et saisissez votre propre adresse. Si
rien n'arrive, consultez le journal du portail (`docker compose logs portal`) et cherchez une ligne qui commence par
*Sending the ... e-mail failed* ; la ligne suivante en donne la raison.

## 5. La première organisation

1. Ouvrez le portail et choisissez *Inscrivez votre église ou organisation*.
2. Indiquez le nom de votre église, votre nom, votre adresse e-mail et un mot de passe.
3. Ouvrez le lien dans l'e-mail de confirmation, puis connectez-vous. Vous êtes maintenant le **propriétaire**.
4. Invitez les autres depuis la page *Organisation*.

**Un portail pour votre seule église :** après l'inscription, mettez `Portal__RegistrationEnabled` à `false` et
redémarrez. Plus personne ne peut inscrire une nouvelle organisation ; les propriétaires peuvent toujours inviter des
personnes.

**Un portail pour plusieurs églises :** laissez l'inscription activée. Chaque église inscrit sa propre organisation ;
les données des organisations sont strictement séparées. Renseignez `Portal__Operator` et `Portal__PrivacyContact`,
et convenez avec les églises de la façon dont vous traitez leurs données (dans l'UE : un accord de traitement des
données).

### Les pages d'administration

Pour aider les églises de votre portail, donnez-vous les pages d'administration : mettez votre propre adresse e-mail
dans `Portal__AdminEmail` et redémarrez. Les pages se trouvent sous `/admin`, par exemple
`https://portal.yourchurch.org/admin`. Sans ce réglage, elles n'existent pas.

1. Au démarrage, le portail envoie un lien à cette adresse. Il faut pour cela `Portal__PublicUrl` et un serveur de
   messagerie qui fonctionne ; sinon, ouvrez `/admin/login` et demandez-y le lien.
2. Ouvrez le lien, choisissez un mot de passe et scannez le code QR avec une application d'authentification sur votre
   téléphone. Les deux sont obligatoires.
3. Connectez-vous sur `/admin/login` avec l'adresse, le mot de passe et un code de l'application.

Ce que vous pouvez y faire :

- **Organisations** : voir chaque organisation avec ses membres et ce qu'elle contient en volume, la renommer, la
  bloquer, la supprimer et lire son journal d'activité. La suppression fonctionne comme pour un propriétaire : tout
  est supprimé après 14 jours, et d'ici là vous ou un propriétaire pouvez l'annuler. Tant qu'une organisation est
  bloquée, ses membres ne peuvent pas utiliser le portail, ses applications liées ne se synchronisent pas et ses liens
  partagés sont désactivés ; rien n'est supprimé.
- **Comptes** : trouver une personne par son nom ou son adresse e-mail, donner une autre adresse e-mail au compte,
  envoyer un lien pour choisir un nouveau mot de passe, désactiver la vérification en deux étapes pour une personne
  qui a perdu son téléphone, et lever un blocage de connexion. Vous ne voyez et ne définissez jamais de mot de passe.
- **Adresses e-mail** : une liste des adresses des propriétaires, ou de tout le monde, pour écrire au sujet du portail
  lui-même.
- **Signalements** : ce que les membres ont signalé dans la discussion. Vous recevez un e-mail à chaque nouveau
  signalement ; l'e-mail n'en contient rien. Un signalement indique qui a signalé qui, dans quel groupe, le motif,
  l'explication et, si le membre l'a joint, le texte du message. Vous ne pouvez pas ouvrir une discussion. Agissez
  via l'organisation ou le compte, ou demandez aux propriétaires de l'organisation de retirer le membre, puis
  choisissez *Marquer comme traité*. Les signalements traités sont supprimés après 90 jours, tout signalement après
  un an. Sans pages d'administration, les signalements sont envoyés par e-mail aux propriétaires de l'organisation.

Bon à savoir :

- L'administrateur n'est membre d'aucune église. Les pages ne montrent ni déroulements, ni chants, ni fichiers, et la
  connexion de l'administrateur n'ouvre rien d'autre dans le portail.
- Tout ce que vous modifiez est inscrit dans le journal d'activité de l'organisation concernée, où ses propriétaires
  le lisent sous *Administrateur du portail*. La personne reçoit un e-mail lorsque son adresse est modifiée ou que la
  vérification en deux étapes est désactivée.
- Mot de passe ou téléphone perdu ? Choisissez *Envoyer le lien* sur `/admin/login`. Le nouveau lien remplace les
  deux.
- Une autre adresse dans `Portal__AdminEmail`, puis un redémarrage, retire aussitôt l'ancien administrateur ; le
  nouveau reçoit un lien.
- Une session se termine après une heure sans utilisation, et cinq tentatives erronées bloquent la connexion pendant
  15 minutes.
- Pour une protection supplémentaire, donnez à `Portal__AdminHost` un nom d'hôte propre, par exemple
  `admin.portal.yourchurch.org`, et faites aussi pointer ce nom vers le portail. Les pages ne répondent alors que sous
  ce nom, ce qui permet à votre proxy inverse ou à votre pare-feu de limiter qui peut les atteindre.

## 6. Clés et sauvegardes

Le dossier de données contient :

| Dossier ou fichier | Contenu |
| --- | --- |
| `portal.db` | La base de données (si SQLite est utilisé) |
| `organisations/` | Les fichiers de chaque organisation, chiffrés |
| `keys/master.key` | La clé principale qui protège les fichiers |
| `keys/dataprotection/` | Les clés des cookies de connexion |
| `mail/` | Les messages qui n'ont pas été envoyés (uniquement sans serveur SMTP) |

**Sauvegardez tout le dossier de données**, par exemple chaque nuit. Avec SQLite, arrêtez le portail un instant ou
utilisez `sqlite3 portal.db ".backup backup.db"` pour obtenir une copie cohérente de la base de données.

**La clé principale** est créée au premier démarrage. Quiconque possède à la fois le dossier de données et la clé
principale peut lire les fichiers. Pour mieux les séparer, conservez la clé ailleurs :

1. Créez une clé **avant** le premier démarrage : `openssl rand -base64 32`.
2. Conservez-la dans un gestionnaire de mots de passe ou un coffre à secrets.
3. Transmettez-la via `Portal__MasterKey`.

Perdre la clé principale rend illisibles tous les fichiers enregistrés. La changer plus tard rend aussi illisibles
les fichiers existants ; faites donc votre choix avant d'envoyer des fichiers. Le portail ne permet pas de changer la clé principale :
c'est un risque accepté, et une bonne sauvegarde de la clé compte donc autant que celle des données :

- Conservez une copie de la clé principale **à part** de la sauvegarde des données (par exemple dans un gestionnaire
  de mots de passe ou un coffre), afin qu'une sauvegarde volée seule soit illisible et qu'un serveur perdu puisse
  quand même être restauré.
- Si la clé est transmise via `Portal__MasterKey`, elle n'est **pas** dans le dossier de données : une sauvegarde du
  seul dossier ne peut pas être restaurée sans elle.
- Testez de temps en temps une restauration, avec la clé prise là où vous la conservez.

## 7. Mise à jour

Le portail met à jour sa base de données lui-même au démarrage.

```sh
docker compose pull
docker compose up -d
```

Faites d'abord une sauvegarde. Images :

- `ghcr.io/dib0/cantibeam-portal:latest` : la version la plus récente.
- `ghcr.io/dib0/cantibeam-portal:<version>` : une version fixe, par exemple `2026.4`.
- `ghcr.io/dib0/cantibeam-portal:test` : la version de développement ; uniquement pour les tests.

## 8. Autres façons de le faire tourner

### Avec MySQL ou SQL Server

Pour les installations plus importantes, utilisez un serveur de base de données. Les fichiers restent dans le
dossier de données ; il faut donc toujours le monter.

```yaml
      Database__Provider: MySql
      Database__ConnectionString: "Server=db;Database=cantibeam;User=cantibeam;Password=..."
```

```yaml
      Database__Provider: SqlServer
      Database__ConnectionString: "Server=db;Database=cantibeam;User Id=cantibeam;Password=...;TrustServerCertificate=True"
```

### Passer à une autre base de données

Le portail peut copier tout le contenu de sa base de données vers une autre, par exemple de SQLite vers MySQL,
ou l'inverse.

1. Faites une sauvegarde et arrêtez le portail.
2. Lancez une fois l'image du portail avec la commande `copy-database`. Les paramètres indiquent où se trouvent
   les données ; `--to` et `--to-connection` indiquent où elles vont :

```sh
docker run --rm -v ./data:/data \
  -e Database__Provider=Sqlite \
  ghcr.io/dib0/cantibeam-portal:latest \
  copy-database --to MySql --to-connection "Server=db;Database=cantibeam;User=cantibeam;Password=..."
```

3. Modifiez `Database__Provider` et `Database__ConnectionString` pour la nouvelle base de données et démarrez le
   portail, avec le même dossier de données et la même clé principale.

La base de données cible doit être vide ; ses tables sont créées pour vous. Les fichiers et les clés restent
dans le dossier de données et ne sont pas copiés. L'ancienne base de données reste telle quelle : vous pouvez
revenir en arrière en rétablissant les anciens paramètres. Pour copier vers SQLite, utilisez `--to Sqlite` : la
base de données devient `portal.db` dans le dossier de données. Une source autre que celle des paramètres
s'indique avec `--from` et `--from-connection`.

### Sur Azure App Service

1. Créez une Web App for Containers (Linux) avec l'image `ghcr.io/dib0/cantibeam-portal:latest`.
2. Ajoutez les paramètres comme *Application settings*, ainsi que `WEBSITES_PORT=8080` et
   `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`.
3. Montez un partage Azure Files sur `/data`.
4. Activez *ARR affinity* (les pages interactives gardent une connexion avec une seule instance) et *WebSockets*.
5. Utilisez `/health` comme chemin de contrôle d'intégrité.
6. Avec plus d'une instance, utilisez Azure SQL (`SqlServer`) et conservez la clé principale dans Key Vault.

### Sans Docker

Installez le runtime ASP.NET Core 10, puis compilez et lancez le portail :

```sh
dotnet publish src/Cantibeam.Portal -c Release -o /opt/cantibeam-portal
cd /opt/cantibeam-portal
ASPNETCORE_URLS=http://127.0.0.1:8080 Portal__DataDirectory=/var/lib/cantibeam-portal dotnet Cantibeam.Portal.dll
```

Faites-le tourner comme un service (systemd sous Linux, un service Windows sous Windows), derrière un serveur web qui
fournit le HTTPS (Caddy, nginx, IIS), et définissez `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`.

Avec nginx, transmettez la mise à niveau WebSocket :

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

### Plusieurs instances

Avec MySQL ou SQL Server, plusieurs instances du portail peuvent tourner derrière un même répartiteur de charge,
pour plus de capacité ou pour garder le portail disponible pendant une mise à jour :

- Chaque instance utilise la même base de données, le même dossier de données (un volume partagé) et la même clé
  principale.
- Activez l'affinité de session (« sticky sessions ») : les pages interactives gardent une connexion avec une
  instance.
- Le nettoyage horaire s'exécute sur une seule instance à la fois, et les limites sur les e-mails de compte et les
  inscriptions valent pour le portail dans son ensemble. Rien n'est à configurer pour cela.
- Les limites sur les tentatives de connexion, le point de jeton et l'API des applications sont comptées par chaque
  instance séparément : avec trois instances, une personne obtient trois fois plus de tentatives. Pour les garder
  strictes, fixez aussi la limite dans le répartiteur de charge ou le proxy inverse, par exemple avec nginx :

```nginx
limit_req_zone $binary_remote_addr zone=portal_strict:10m rate=20r/m;

location ~ ^/(account|oauth/token) {
    limit_req zone=portal_strict burst=10 nodelay;
    proxy_pass http://portal_instances;
    # ...the same proxy_set_header lines as above
}
```

SQLite ne peut pas être partagé entre plusieurs instances : avec SQLite, faites tourner une seule instance.

## 9. Lier les applications Cantibeam

Sur chaque ordinateur équipé de Cantibeam : *Outils > Portail...*, saisissez l'adresse du portail et choisissez
*Lier*. Le navigateur s'ouvre ; connectez-vous et donnez votre accord. Seuls les propriétaires, et les membres
autorisés par un propriétaire, peuvent lier une application. Voir le [guide de l'utilisateur](user-guide.fr.md).

### Assistants IA (MCP)

Les propriétaires peuvent activer les assistants IA pour leur organisation. Les membres connectent alors un système
d'IA, comme Claude, à `https://portal.yourchurch.org/mcp` (voir le [guide de l'utilisateur](user-guide.fr.md#connecter-un-assistant-ia)).
Rien n'est à installer pour cela, mais :

- le portail doit être joignable en HTTPS depuis Internet : des services comme Claude se connectent depuis leurs
  propres serveurs, pas depuis l'ordinateur de la personne ;
- définissez `Portal__PublicUrl`, pour que les adresses que le portail donne aux systèmes d'IA soient justes ;
- le proxy inverse doit transmettre `/mcp`, `/oauth/...` et `/.well-known/...` sans les modifier (Caddy le fait de
  lui-même).

Les systèmes d'IA s'enregistrent eux-mêmes (OAuth Dynamic Client Registration). Les enregistrements qu'aucune
connexion n'utilise sont supprimés après 90 jours.

## 10. Dépannage

| Problème | Ce qu'il faut vérifier |
| --- | --- |
| La page ne se charge pas | `docker compose ps` et `docker compose logs` ; le nom de domaine pointe-t-il vers le serveur ; les ports 80 et 443 sont-ils ouverts ? |
| *Access denied* sur le dossier de données au démarrage | `sudo chown -R 1654 data` |
| Les pages se chargent, mais les boutons ne font rien | Le proxy inverse doit transmettre les WebSockets (Caddy le fait de lui-même). |
| Les liens dans les e-mails pointent vers `localhost` ou `http` | Définissez `Portal__PublicUrl`. |
| Aucun e-mail n'arrive | Voir la section 4. |
| Tout le monde reçoit *Trop de tentatives* | Derrière un proxy, définissez `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`, sinon tous les visiteurs semblent venir de l'adresse du proxy. |
| *Portal:MasterKey must be 32 bytes in base64* | La clé n'est pas une clé valide : créez-en une avec `openssl rand -base64 32`. |
| L'envoi de grandes vidéos échoue | Augmentez `Portal__MaxUploadMegabytes`, ainsi que la limite d'envoi du proxy inverse (`client_max_body_size` pour nginx). |
| Le portail est-il en bonne santé ? | `https://portal.yourchurch.org/health` répond `Healthy`. |
| Un système d'IA ne parvient pas à se connecter | Un propriétaire a-t-il activé les assistants IA ? Ouvrez `https://portal.yourchurch.org/.well-known/oauth-protected-resource` : `resource` doit être l'adresse `https://.../mcp`. Sinon, définissez `Portal__PublicUrl`. |
