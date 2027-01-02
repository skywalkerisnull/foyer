# Getting started

Two ways in. [Look round](#look-round-with-a-made-up-family) takes one computer and half an hour, most of it waiting. [Set it up for your home](#set-it-up-for-your-home) takes an evening.

You should be comfortable typing commands in a terminal. You don't need to know .NET, PostgreSQL or OpenID Connect.

**What has been tried.** Every command here was run on Linux, unless a line says **Not tried**. The installation for a home was rehearsed on one computer: in another folder than `/srv/foyer`, with a certificate of Caddy's own, with a stand-in for the sign-in provider, from a local copy of the repository rather than GitHub's, and with the proxy's ports open to that computer alone. The one `sudo` line wasn't run. So whatever needs a real domain, a real provider or a phone is marked.

- [What you need](#what-you-need)
- [Look round with a made-up family](#look-round-with-a-made-up-family)
- [Set it up for your home](#set-it-up-for-your-home)
- [The first person in](#the-first-person-in)
- [Turn on the parts you want](#turn-on-the-parts-you-want)
- [On your phone](#on-your-phone)
- [Back it up, and prove it](#back-it-up-and-prove-it)
- [Update, and go back](#update-and-go-back)
- [Open it to the internet](#open-it-to-the-internet)
- [When something's wrong](#when-somethings-wrong)

## What you need

To look round:

- A computer with [Docker](https://docs.docker.com/get-docker/) and its Compose plugin (`docker compose version` answers), and git
- About 5 GB of disk and 3 GB of free memory
- Chrome, Edge or Firefox. Safari won't stay signed in, because it doesn't keep a secure cookie from a plain `http` address

For your home, also:

- A computer that stays on. A small server or a NAS that runs Docker will do
- A domain name you control. A phone needs `https` for notifications and for the app, and signing in needs an address that doesn't change
- An account with a sign-in provider that speaks OpenID Connect. This guide has steps for Microsoft Entra ID, and for Keycloak, which you can run yourself

## Look round with a made-up family

```bash
git clone https://github.com/skywalkerisnull/foyer.git
cd foyer/deploy/try
docker compose up -d --build
```

The first time, this downloads and builds for some minutes. Then make up a household, with two weeks of meals, eighteen months of money, a baby, a garden and a house:

```bash
docker compose run --rm fill
```

It takes a minute or two, and refuses if there's anything in this Foyer already.

Open <http://localhost:5620>. The sign-in page is the stand-in's own and rather bare. Type `Alex` as the user and leave the rest empty. To see it as a child does, sign out and type `Ella`. Alex and Sam are the adults, Ella and Robin the children, and Pip is the baby.

Some things to try:

- **Mise**, Plan: tonight's dinner, under "Start cooking"
- **Prospera**, Activity, then Money flow: where the money went
- **Potager**, Garden: press a bed
- **Tablinum**, Things: the dishwasher and its papers

The weather needs a place: choose one in Settings, under Shared, and it's asked of Open-Meteo from then on.

To start again, or when you've finished, this removes it with everything in it:

```bash
docker compose down -v
```

> **Never put this one on the internet, and never put real records in it.** Its sign-in is a stand-in made for testing. It has no passwords: whoever types `Alex` is Alex. That's why it listens on `127.0.0.1`, which only your own computer can reach. Don't change that, and don't point a proxy or a tunnel at it.

## Set it up for your home

The examples use `foyer.home.example` for the address, and `/srv/foyer` for the folder on the server. Put your own in place of them.

### 1. Get it

On the server:

```bash
sudo mkdir -p /srv/foyer && sudo chown "$USER" /srv/foyer
git clone https://github.com/skywalkerisnull/foyer.git /srv/foyer/source
cd /srv/foyer/source
scripts/version.sh | cut -d+ -f1
```

The last line says a number, such as `0.1.170`, which ends in how many changes there have been since 0.1 began. It's the newest build's. Put it in `.env` as `FOYER_TAG`. The image is downloaded when Foyer starts, for x86-64 or arm64 (a Raspberry Pi, say), whichever your server is. One is built for every change, and is [there](https://github.com/skywalkerisnull/foyer/pkgs/container/foyer) about a quarter of an hour after it. About, in the menu under your initial, says which build is running, from which commit, and when it was built.

To build it yourself instead, run `docker build -t foyer:mine .` and set `FOYER_IMAGE=foyer` and `FOYER_TAG=mine`.

Copy what the server needs, so that an update of the source never touches your settings:

```bash
cp -r deploy/docker-compose.yml deploy/feeding /srv/foyer/
cp deploy/example.env /srv/foyer/.env
chmod 600 /srv/foyer/.env
```

### 2. A network

Foyer, its database and the proxy share a Docker network, `shared`. Giving it a range of its own lets the proxy keep one address, which Foyer needs to know:

```bash
docker network create --subnet 172.30.0.0/24 --ip-range 172.30.0.128/25 shared
```

Docker gives out the upper half by itself, which leaves `172.30.0.2` for the proxy. If your home already uses `172.30.0.x`, choose another range and use it below too.

### 3. PostgreSQL

If you have a PostgreSQL 17 container already, put it on `shared` with the name `postgres`, and skip to the database. Otherwise:

```bash
openssl rand -hex 24 > /srv/foyer/postgres-password && chmod 600 /srv/foyer/postgres-password
docker run -d --name postgres --restart unless-stopped --network shared \
  -e POSTGRES_PASSWORD="$(cat /srv/foyer/postgres-password)" -v postgres-data:/var/lib/postgresql/data postgres:17-alpine
```

It publishes no port, so only containers on `shared` can reach it. Now a user and a database for Foyer. Make a password first, and keep it for `.env`:

```bash
FOYER_DB_PASSWORD=$(openssl rand -hex 24); echo "$FOYER_DB_PASSWORD"
docker exec -i postgres psql -U postgres -v ON_ERROR_STOP=1 <<SQL
CREATE USER foyer PASSWORD '$FOYER_DB_PASSWORD';
CREATE DATABASE foyer OWNER foyer;
SQL
```

Foyer makes its own tables when it starts. Prospera also needs PostgreSQL's extension `btree_gist`, which Foyer adds by itself when it owns the database, as here.

### 4. Signing in

Foyer keeps no passwords. A sign-in provider checks who someone is, and Foyer trusts its answer. **Not tried:** the steps below are how the one long-running installation was set up, but they weren't followed again for this guide, and Microsoft moves its pages about.

#### With Entra ID

In the [Entra admin centre](https://entra.microsoft.com), signed in as somebody who may register applications:

1. **App registrations, New registration.** Name it Foyer. Choose accounts in this organisation only. Under redirect address choose **Web**, and give `https://foyer.home.example/signin-oidc`. From its overview, note the **Application (client) ID** and the **Directory (tenant) ID**.
2. **Authentication.** Add a second redirect address, `https://foyer.home.example/signout-callback-oidc`. As the front-channel logout address give `https://foyer.home.example/signout-oidc`. Leave both boxes for implicit grant empty.
3. **A certificate**, by which Foyer proves it's Foyer. Unlike a secret, it's never typed or sent. On the server:

   ```bash
   mkdir -p /srv/foyer/certs && cd /srv/foyer/certs
   (umask 077; openssl req -x509 -newkey rsa:3072 -sha256 -days 730 -nodes -subj "/CN=foyer" -keyout foyer.key -out foyer.crt
    openssl pkcs12 -export -inkey foyer.key -in foyer.crt -out entra.pfx -passout pass:)
   docker run --rm -v "$PWD":/certs postgres:17-alpine sh -c 'chown 1654 /certs/entra.pfx && chmod 400 /certs/entra.pfx'
   rm foyer.key
   ```

   1654 is the user Foyer runs as in its container. Upload `foyer.crt`, and only that, under **Certificates & secrets, Certificates**. It lasts two years: put a reminder in your calendar, because nobody can sign in once it's over.
4. **Expose an API.** Accept the address it offers (`api://<client ID>`), and add a scope called `access` that admins and users can agree to.
5. **API permissions.** Add that scope from **My APIs**, then press **Grant admin consent**.
6. **Manifest.** Set `requestedAccessTokenVersion` (in older manifests `accessTokenAcceptedVersion`) to `2`.
7. **App roles.** Add two, for users and groups, with the values `parent` and `child`. Those exact words are what Foyer looks for. A `parent` is what Foyer calls an adult.
8. **Enterprise applications, Foyer.** Under **Properties**, set **Assignment required** to yes. Under **Users and groups**, add each person with their role. Nobody else can sign in.

#### With Keycloak

[Keycloak](https://www.keycloak.org) is free and runs on your own server, so nobody outside your home knows who signs in. Tried with version 26.4 and made-up people on one computer, without `https`: signing in, an adult, a child, somebody with no role, staying signed in, a role taken away, and signing out.

You need a Keycloak that your phones and Foyer's container can both open at the same `https` address, such as `https://auth.home.example`.

1. Put your own address in the ready-made settings, from the folder with Foyer's code:

   ```bash
   sed 's#https://foyer.home.example#https://foyer.your-domain.example#g' deploy/keycloak/foyer-realm.json > foyer-realm.json
   ```

2. In Keycloak's admin pages, choose **Create realm** and give it that file. It makes a realm called `foyer` with one client, `foyer`, and the roles `parent` and `child`. A `parent` is what Foyer calls an adult.
3. **Users.** Add each person with a first name and a password, and give them one of the two roles under **Role mapping**. Nobody without one gets past the door.
4. **Clients, foyer, Credentials.** Copy the client secret into `.env`, never into the code.

In `.env`, step 5's lines are then:

| Line | Value |
|---|---|
| `FOYER_AUTH_AUTHORITY` | `https://auth.home.example/realms/foyer` |
| `FOYER_AUTH_CLIENT_ID` | `foyer` |
| `FOYER_AUTH_AUDIENCE` | `foyer-api` |
| `FOYER_AUTH_SCOPE` | `profile` |
| `FOYER_FIRST_IN`, `FOYER_RUN_BY` | The user name in Keycloak, such as `alex` |

It uses a client secret, so it also needs the `docker-compose.override.yml` and the two lines in `.env` at the end of the next section.

#### With another provider

**Not tried** with any but the two above. Foyer uses the ordinary code flow with PKCE, so any OpenID Connect provider should do that gives it:

- its settings at `<authority>/.well-known/openid-configuration`, over `https`
- a client that may come back to `/signin-oidc` and `/signout-callback-oidc`
- an ID token with `sub`, `name` and `preferred_username`
- an access token that is a JWT, with Foyer's audience (`FOYER_AUTH_AUDIENCE`), the scope you ask for (`FOYER_AUTH_SCOPE`) in `scp` or `scope`, and Foyer's client ID in `azp`, `appid` or `client_id`
- in both, a claim `roles` with `parent` or `child` in it

If your provider calls that claim something else, set `Auth__RoleClaimType` to its name. If its words for the roles are different, set `Auth__RoleMap__adult__0` and `Auth__RoleMap__child__0` to them.

Many providers give a client secret and don't take a certificate. Then put a file `docker-compose.override.yml` beside `docker-compose.yml`, which Compose reads by itself:

```yaml
services:
  foyer:
    environment:
      Auth__ClientCertificatePath: ""
      Auth__ClientSecret: ${FOYER_CLIENT_SECRET:?set FOYER_CLIENT_SECRET}
```

Add `FOYER_CLIENT_SECRET=…` to `.env`, and set `FOYER_CERTIFICATE=/dev/null`, as Compose asks for one all the same.

### 5. Fill in `.env`

Open `/srv/foyer/.env`. It says what each line is. For this guide:

| Line | Value |
|---|---|
| `FOYER_TAG` | The build's number, from step 1 |
| `FOYER_DB_PASSWORD` | From step 3 |
| `FOYER_URL` | `https://foyer.home.example` |
| `FOYER_PROXY` | `172.30.0.2`, which step 6 gives the proxy |
| `FEEDING_CAMERA_HOST` | This server's address at home. Any value will do without a camera |
| `FOYER_AUTH_AUTHORITY` | `https://login.microsoftonline.com/<tenant ID>/v2.0` |
| `FOYER_AUTH_CLIENT_ID`, `FOYER_AUTH_AUDIENCE` | The client ID, in both |
| `FOYER_AUTH_SCOPE` | `api://<client ID>/access` |
| `FOYER_CERTIFICATE` | `/srv/foyer/certs/entra.pfx` |
| `FOYER_FIRST_IN` | The name you sign in with, such as `alex@home.example`. You need it to open Prospera |
| `FOYER_RUN_BY` | The same, if you want to change the server's own limits from its pages |

Links that fill a trolley at Coles are on in `docker-compose.yml`. Mise's own product search is off: it asks under a partner's name, `COLES_SEARCH_PARTNER`, and needs that partner to have agreed with you. Another household's name isn't yours to use, so nothing here gives you one. Outside Australia, set `Coles__Enabled: "false"` in `docker-compose.override.yml`.

Photos go in a Docker volume unless you say otherwise: [where files go](#where-files-go) has the other ways. It's easiest to choose now.

Start it:

```bash
cd /srv/foyer
docker compose up -d
docker logs foyer
docker exec postgres psql -U postgres -d foyer -c '\dn'
```

The last line lists a schema for `home` and one for each part. If Foyer stops at once, its log says which setting is wrong.

### 6. The proxy and its certificate

The proxy takes `https` from browsers and passes it on. This uses [Caddy](https://caddyserver.com), which gets and renews certificates by itself. If you have another proxy, point it at port 5620 of this server, have it send `X-Forwarded-For`, `X-Forwarded-Proto` and `X-Forwarded-Host`, and put its address in `FOYER_PROXY`.

Make `/srv/foyer/Caddyfile`:

```
foyer.home.example {
	reverse_proxy foyer:8080
}
```

```bash
docker run -d --name caddy --restart unless-stopped --network shared --ip 172.30.0.2 -p 80:80 -p 443:443 \
  -v /srv/foyer/Caddyfile:/etc/caddy/Caddyfile:ro -v caddy-data:/data caddy:2
```

For a certificate, the name has to lead to this server and Let's Encrypt has to be able to reach it on port 80 or 443. If Foyer is to stay inside your home, you need a [DNS challenge](https://caddyserver.com/docs/automatic-https#dns-challenge) instead, for which Caddy needs a plugin for your DNS company. **Not tried:** a real certificate. This was tried with `tls internal` in the Caddyfile, which is a certificate that only Caddy vouches for.

Check it from another computer:

```bash
curl -s -o /dev/null -w '%{http_code}\n' https://foyer.home.example/health/ready
```

`200` means Foyer and its database are up.

Port 5620 opens on the server itself alone. If your proxy is on another computer, set `FOYER_LISTEN` in `.env` to this server's address at home, and let only the proxy reach that port.

## The first person in

Open `https://foyer.home.example` and sign in. Foyer makes you one of the household, from the first name your provider gave.

1. Home offers to **set up Foyer**, and it's always in an adult's menu, under your initial. It asks which apps you'd like, who else uses it, and where home is: its town for the weather, its time, and which number to ring in an emergency. Then it helps you put Foyer on your phone. Whoever runs Foyer is asked about backups too, and again in a year. Stop and come back whenever you like.
2. **Who else uses it:** add the others, or let each sign in. Someone who signs in for the first time is asked which of the people there they are, and an adult confirms it under **Needs a look**; until then they can do only what anyone new can. Somebody who never signs in, such as a baby, is added here. Foyer can't send an invitation: you give each their account at your sign-in provider, and Foyer's address.
3. Everybody opens **Notifications** on their own phone.

Whether someone is an adult or a child comes from the sign-in provider, never from Foyer's pages.

## Turn on the parts you want

Setup asks which you'd like, and turns the others off. Until you've said, all five are on, except that Prospera is closed until someone is let in.

- **For the whole home:** Settings, Apps, then the part's switch. Turned off, it's hidden, and nothing is deleted. Smaller pieces can be turned off the same way, such as the seed bank or medicines.
- **Left out of the server:** `FOYER_MODULES` in `.env`.
- **For one person:** People, Edit beside their name, then what they can do.

What each needs to begin:

| Part | First |
|---|---|
| Mise | Add a recipe, or paste a recipe's address. Or start with our Pizza: Recipes, Meals, "Meals to start with". Then plan a dinner |
| Prospera | Whoever is in `FOYER_FIRST_IN` lets themselves in on their own page under People, then lets in the other adults. Each opens Prospera and says who they are there. Then import a bank file |
| Feeding | The baby's name and birthday. Foyer starts with no foods and no medicines: add them as you need them |
| Potager | Your climate, where home is, and a bed or two |
| Tablinum | One appliance, with a photo or PDF of its receipt |

If you add these later, each has its own page:

- Lumen, the assistant, and its language model: [deploy/lumen.md](../deploy/lumen.md). Foyer talks to every model through a [LiteLLM](https://docs.litellm.ai) gateway: the one you have already, or the one in `docker-compose.yml`. Which company or model is behind it is your choice, one on your own computer included. It costs money if a company runs the model, and it sends that company what's looked up to answer you
- The camera and the baby's room: [deploy/feeding/README.md](../deploy/feeding/README.md)
- An AI assistant of your own, such as Claude: [assistants.md](assistants.md). It gets only what each person allows. Not yet tried with a real Entra ID
- Microsoft 365 calendars and Home Assistant: **Connections**, in Foyer. For Microsoft 365, the registration also needs the redirect address `https://foyer.home.example/connections/microsoft-365/callback` and the delegated Graph permission `Calendars.Read`. **Not tried** for this guide
- Google Calendar: below

### Services given on pages

Whoever `FOYER_RUN_BY` names can give these under **Running Foyer**, with nothing to restart: the [AI gateway](../deploy/lumen.md) and its models, the [nursery camera and weather station](../deploy/feeding/README.md), the Coles search's partner name and Google Calendar (below). Secrets are kept encrypted and never shown.

A line for one of them in the server's files still works, wins, and locks its page. **Keep these here instead** on that page copies what the files say into Foyer, secrets included; then take the lines it names out of the files and `docker compose up -d`. An address that is this server itself or one of Foyer's own containers can't be copied. If the files are changed after copying, the page says the two differ. What was agreed to for AI holds for one gateway address: change it, here or in the files, and every app has to be agreed to again. Back up Foyer's keys with its database: without them the secrets can't be read and have to be given again.

### Google Calendar

Each person can connect their own Google account on **Connections**, once you've given Foyer a client of your own at Google. Foyer only reads: the list of their calendars, and what's on in the ones that are theirs. Calendars shared with them, or subscribed to, come by their address instead. **Not tried** against Google: these steps follow Google's documentation as read on 1 January 2027, and its pages move.

In the [Google Cloud console](https://console.cloud.google.com):

1. Make a project.
2. **APIs & Services, Library**: find the **Google Calendar API** and **Enable** it.
3. **Google Auth platform, Branding**: give the app a name, such as Foyer, and a support email.
4. **Audience**: choose **External**. (**Internal** is only for a Google Workspace organisation, and only its own accounts can connect then.) Don't set the project up as one for personal use: that limits it to your own account for good.
5. **Data Access, Add or remove scopes**: add `https://www.googleapis.com/auth/calendar.calendarlist.readonly` and `https://www.googleapis.com/auth/calendar.events.owned.readonly`.
6. **Clients, Create client**: type **Web application**, with the authorised redirect URI `https://foyer.home.example/connections/google/callback`. It must be `https` and a name, not a bare IP address. Copy the secret then: Google shows it in full only once.
7. **Audience, Publish app**, so the status is **In production**.

**Don't leave it in Testing.** There, only the test users you list can connect, and what they agree to runs out **after 7 days**: everyone would have to connect again each week.

Published but not verified by Google, the app shows each person a warning that Google hasn't verified it before they can agree. For a few people who all know you, Google's documentation says verification isn't needed: go on past the warning. Google limits how many accounts may agree to an unverified app (100).

Then give both to Foyer, on its page for them: sign in as someone `FOYER_RUN_BY` names, open **Running Foyer**, then **Google Calendar** (or **Set up Google Calendar** on Connections). The page shows the redirect address and the two scopes to copy. It's in use at once, with no restart. The secret is kept encrypted, as people's tokens are, and never shown again.

Or put them in the server's files instead, in `.env`, and run `docker compose up -d`. What the files say wins, and the page then can't change it:

```
FOYER_GOOGLE_CLIENT_ID=…apps.googleusercontent.com
FOYER_GOOGLE_CLIENT_SECRET=…
```

Each person then presses **Connect** under Google Calendar and ticks both permissions. If the client ID is changed or removed, everyone connected has to connect again.

A connection also stops if its person removes Foyer at Google, or if it isn't used for six months; Connections then says to connect again. Google deletes a client nothing has used for six months, after emailing a warning. A work or school account may not be allowed by its administrator.

Sources: [refresh tokens](https://developers.google.com/identity/protocols/oauth2), [audience and Testing](https://support.google.com/cloud/answer/15549945), [clients](https://support.google.com/cloud/answer/15549257), [when verification isn't needed](https://support.google.com/cloud/answer/13464323), [Calendar scopes](https://developers.google.com/workspace/calendar/api/auth).

## On your phone

**Not tried** for this guide, as it needs a real address.

- **iPhone or iPad** (iOS 16.4 or later): open Foyer in Safari, tap Share, then **Add to Home Screen**. Open it from there. Notifications work only in that one.
- **Android:** open it in Chrome, then **Install app** or **Add to Home screen** in the menu.

Then open **Notifications** in Foyer, press **Turn on notifications on this phone**, and **Send a test**. Each person chooses their own kinds and times.

The message goes through Apple, Google or Mozilla, encrypted so that they can't read it. The server has to be able to reach the internet, but the internet needn't reach the server.

Without a connection, pages you've opened lately still open, and much of what you'd log or tick waits on the phone until it's back. A bar at the top says so.

## Closing a home, and deleting it

An adult can close the home in **Setup**. Then nothing works but signing in, taking a copy of everything and opening it again. Every adult is told, and any of them can open it again.

It's kept until you turn deleting on, with `FOYER_DELETING_ON=true` in `.env`. A home that's closed after that is deleted 30 days later, and that can't be undone. One that was closed before stays. **It isn't ready yet:** until every app's records say whose they are, Foyer refuses, and the log says why.

Foyer remembers which homes were deleted in two places: the database, and the Docker volume `foyer-deleted`. So if you put back a backup from before, the home is deleted again before anybody can open it. That only works if the second place isn't put back with the first:

- Leave `foyer-deleted` out of the database's backups, and never put an older one back.
- Only homes' ids and times are in it. A folder of the server's own does too: `FOYER_DELETED_FOLDER`.
- With a compose file of your own, `Deleting__Store` can be `azure` or `s3` in place of a volume, with the same lines as for files under `Deleting__`. Give it a container or bucket of its own: `foyer-deleted` unless `Deleting__Container` or `Deleting__Bucket` says otherwise.
- If Foyer says that it can't tell which homes are deleted and doesn't start, that place is named and can't be reached.

## Where files go

Photos are kept as files. `FOYER_FILES_STORE` in `.env` says where, and [`example.env`](../deploy/example.env) has the lines each one needs:

| `FOYER_FILES_STORE` | What it needs | How it's backed up | Choose it when |
|---|---|---|---|
| `volume`, or nothing | Nothing: Compose makes the Docker volume `foyer-files`. Or a folder of yours, in `FOYER_FILES_FOLDER` | With the rest, below | Foyer runs on one server at home |
| `s3` | An address, two keys and a bucket of any store that speaks S3 | The store's own way, or `rclone` | You have one already |
| `azure` | A storage account in Azure | Azure's own way | The rest of what you have is in Azure |
| `database` | Nothing | It's in the database's backup | You want one thing to back up, and don't mind that it grows |

**To have `s3` without a store of your own,** the compose file has SeaweedFS, which only Foyer can reach. In `.env`, add `files` to `COMPOSE_PROFILES`, set `FOYER_FILES_STORE=s3` and `FOYER_FILES_ENDPOINT=http://files:8333`, and make up `FOYER_FILES_ACCESS_KEY` and `FOYER_FILES_SECRET_KEY`.
Foyer makes the bucket itself. Give each Foyer a bucket of its own.

**To change it later,** copy first. Fill in the new one's lines in `.env`, leave `FOYER_FILES_STORE` as it is, then:

```bash
cd /srv/foyer
docker compose up -d
docker compose run --rm foyer files copy --from volume --to s3
```

It says how many files it copied, each checked, and deletes nothing. If it stops half way, run it again. Then set `FOYER_FILES_STORE=s3` and run `docker compose up -d`. If anyone added a photo in between, run the copy once more. When all is well for a while, remove the old volume yourself.

If something is wrong with it, Foyer runs without photos, and says why on **Settings, Running Foyer** and in its log.

**One place, one Foyer.** Foyer leaves a small file there, `foyer-mark.txt`, that says whose the photos are. If it finds another Foyer's, or photos it knows nothing about, it adds none and removes none, and Running Foyer says so. That happens when two have been given the same bucket or folder, or when Foyer was started on a new database.
Give this one a place of its own. Or, if the photos there are its own, restore the database they belong to, or say that they're this one's:

```bash
docker compose run --rm foyer files claim
```

After that, photos that no recipe here has are removed in 30 days. To try out a backup while the first Foyer still runs, give the second its own place first: the mark can't tell the two apart.

## Back it up, and prove it

Three things hold everything, and each is little use without the others:

- the database `foyer`
- the volume `foyer-keys`, which opens what's encrypted in the database, such as the tokens of your connections
- the volume `foyer-files`, with the photos. If you chose another place for them, that one instead, unless it's the database

Keep `.env` and the certificate too. This copies all of it into one folder:

```bash
cd /srv/foyer
(umask 077; d=backup-$(date +%F); mkdir -p $d
 docker exec postgres pg_dump -U postgres -Fc foyer > $d/foyer.dump
 docker run --rm -v foyer_foyer-keys:/keys:ro postgres:17-alpine tar -c -C /keys . > $d/foyer-keys.tar
 docker run --rm -v foyer_foyer-files:/files:ro postgres:17-alpine tar -c -C /files . > $d/foyer-files.tar
 docker run --rm -v "$PWD/certs":/certs:ro postgres:17-alpine cat /certs/entra.pfx > $d/entra.pfx
 cp .env docker-compose*.yml Caddyfile $d/)
```

The files come after the database, so that no photo in it is missing from them. With `s3`, copy the bucket instead of that line. For the one in the compose file, that's its volume: stop it for the moment it takes, as Foyer goes on without it.

```bash
docker compose stop files
docker run --rm -v foyer_foyer-s3:/data:ro postgres:17-alpine tar -c -C /data . > backup-$(date +%F)/foyer-s3.tar
docker compose start files
```

Of any other store, [rclone](https://rclone.org) takes a copy: `rclone sync store:foyer /srv/backup/foyer-files`.

Run it every night, from cron or whatever your server has, and get the folder off the server: a copy on the same disk goes with the disk. **Guard it.** Whoever has it has everything in Foyer.

**A backup you haven't restored is a guess.** This puts one into a database beside the real one, and touches nothing else:

```bash
docker exec postgres createdb -U postgres -O foyer foyer_check
docker exec -i postgres pg_restore -U postgres -d foyer_check --exit-on-error < backup-$(date +%F)/foyer.dump
for db in foyer foyer_check; do
  docker exec postgres psql -U postgres -d $db -Atc 'SELECT (SELECT count(*) FROM home.people), (SELECT count(*) FROM mise.recipes)'
done
docker exec postgres dropdb -U postgres foyer_check
```

The two lines of figures should match. Do it now, and then a few times a year.

To restore for real, onto a new server: follow the guide to the end of step 3, put `.env`, the compose files, `feeding/` and the certificate back (`chown` it again, as in step 4), then

```bash
docker exec -i postgres pg_restore -U postgres -d foyer --exit-on-error < foyer.dump
docker volume create foyer_foyer-keys
docker run --rm -i -v foyer_foyer-keys:/keys postgres:17-alpine tar -x -C /keys < foyer-keys.tar
docker volume create foyer_foyer-files
docker run --rm -i -v foyer_foyer-files:/files postgres:17-alpine tar -x -C /files < foyer-files.tar
docker compose up -d
```

Compose warns that it didn't make the volumes itself. That's harmless.

## Update, and go back

Back up first, always. Then:

```bash
cd /srv/foyer/source
git pull --ff-only
scripts/version.sh | cut -d+ -f1
diff deploy/docker-compose.yml ../docker-compose.yml
comm -23 <(grep -oE '^#?[A-Z_]+=' deploy/example.env | tr -d '#' | sort) <(grep -oE '^#?[A-Z_]+=' ../.env | tr -d '#' | sort)
```

The last two lines show what has changed in `docker-compose.yml`, and which settings your `.env` doesn't have yet. Copy the first across when it has changed, and add what you want of the second. Set `FOYER_TAG` to the number it says, then `docker compose up -d`. Foyer brings its tables up to date as it starts, which can take a minute.

**To go back,** set `FOYER_TAG` to the number you had before and run `docker compose up -d` again. Tables aren't changed back. Builds close to each other are meant to run on the same ones. Further back than that, or if Foyer won't start, restore the backup you took:

```bash
docker compose stop foyer
docker exec postgres dropdb -U postgres foyer
docker exec postgres createdb -U postgres -O foyer foyer
docker exec -i postgres pg_restore -U postgres -d foyer --exit-on-error < backup-2026-01-01/foyer.dump
docker compose up -d
```

What was added since that backup is lost. The files need nothing: a photo's are kept for 30 days after it's removed, so an older database still finds them.

`docker image prune -a` clears old images, but keep the version before.

## Open it to the internet

You may not need to. A VPN into your home, such as WireGuard, gives your own phones all of Foyer and strangers nothing. **Not tried** for this guide.

If you open it:

- [ ] The sign-in is a real provider, never the one in `deploy/try`
- [ ] Two-step sign-in is on for every adult at that provider. Foyer is as safe as those accounts
- [ ] Only people you've assigned can sign in (**Assignment required**, in Entra)
- [ ] Only ports 80 and 443 go from the router to this server. Never 5620, 5432, or the camera's 8889
- [ ] `FOYER_PROXY` is the proxy's own address, so nobody can pretend to be asking from elsewhere
- [ ] A backup is kept somewhere else, and you've restored one
- [ ] You'll update it: Foyer, PostgreSQL, the proxy, Docker and the server

From a phone with its Wi-Fi off, open the address. It should send you to your provider, and somebody you haven't assigned shouldn't get past it. Then see that nothing answers without signing in:

```bash
curl -s -o /dev/null -w '%{http_code}\n' https://foyer.home.example/v1/people
```

`401` is right.

## When something's wrong

`docker logs foyer` is the first place to look. It never holds names, amounts or what somebody wrote, so it's safe to share after a glance.

| What you see | Why, and what to do |
|---|---|
| Compose says `set FOYER_…` | That line is missing from `.env`, or you're not in `/srv/foyer` |
| `network shared declared as external, but could not be found` | Step 2 |
| Foyer keeps restarting, and the log has `password authentication failed` | `FOYER_DB_PASSWORD` isn't the one the user was made with. `docker exec -it postgres psql -U postgres -c '\password foyer'` sets it again |
| The container keeps restarting, and the log says "Foyer can't sign in with the certificate" | The line says why. It must be a `.pfx` with its key, and belong to uid 1654 |
| The provider says the redirect address doesn't match | It must be the same to the letter, with `https`. If Foyer sent `http`, `FOYER_PROXY` is wrong: see the next line |
| Signing in goes round in circles, or addresses begin with `http` | Foyer doesn't believe the proxy. `docker inspect caddy` shows its address: put it in `FOYER_PROXY` |
| "That isn't open to you" after signing in | The provider sent no role Foyer knows. The log says which it did send. Check the app roles and who has them |
| Signed out every so often | Someone stays signed in for 30 days after they last used Foyer, and 180 at most: whoever runs Foyer can change both in Settings, under Foyer itself. If it's every hour or so, the provider gives no refresh token. With Entra ID, look for "didn't renew" or "couldn't be asked" in the log |
| There's no **Add a photo**, or it says photos can't be kept | Whoever is in `FOYER_RUN_BY` sees why in Settings, Running Foyer. The log says it too: look for `Files__`. If it's that Foyer can't write in the folder: `docker run --rm -v foyer_foyer-files:/files postgres:17-alpine chown -R 1654 /files` |
| Prospera isn't there | It shows only to those let in. Check `FOYER_FIRST_IN` is exactly the name you sign in with |
| Something chosen in Settings keeps Foyer from working | `FOYER_SETTINGS_IGNORE=true` in `.env`, start it, put the setting right, and take the line out again |
| No notifications | Press **Send a test**. On an iPhone, Foyer must be opened from the Home Screen. The server must reach the internet |
| Somebody lost their account for good | In Prospera, [free their place](prospera/lost-sign-in.md) |
