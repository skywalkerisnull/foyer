# Feeding on the server

Feeding needs nothing here to log and show records. The camera, Lumen and the room's temperature each need the lines below, beside `docker-compose.yml`. Any one can be left out. Values are typed on the server and never go in the repository.

Where the camera is, the weather station and the AI gateway can be given on pages instead, by whoever `FOYER_RUN_BY` names (**Running Foyer**). For the camera keep `COMPOSE_PROFILES=camera`, `FEEDING_CAMERA_PASSWORD`, `FEEDING_CAMERA_HOST` and the three `Camera__` lines below, and leave out `FEEDING_CAMERA_SOURCE`: Foyer tells the camera's server where the camera is, through its control API on the network they share (never publish port 9997). That needs the `mediamtx.yml` beside this file. The camera's own name and password can be pasted with the address or given in their own boxes; only where the address leads is ever shown again. Foyer tells the camera's server things as `foyer-control`, which can do nothing else, and watches as `foyer`, which can't change anything. `FEEDING_CAMERA_CONTROL_PASSWORD` in `.env` gives the first a password of its own (hex, as above). Without one the two passwords are the same, and the separate user protects nothing: whoever has the password can use either name. The compose file and `mediamtx.yml` go together, so update both. The room needs no lines at all, but for `Ecowitt__PollMinutes` if wanted. If Feeding runs in a container of its own, give it and the front the same lines: the page shows and copies what the front was given, and doesn't see what Feeding's container was told.

| For | In `.env` | In `feeding.env` |
| --- | --- | --- |
| The camera | `COMPOSE_PROFILES=camera`, `FEEDING_CAMERA_SOURCE=rtsp://…`, `FEEDING_CAMERA_PASSWORD=<openssl rand -hex 24>` | `Camera__Gateway=http://feeding-camera:8889/nursery/whep`, `Camera__User=foyer`, `Camera__Password=` the same password, `Camera__ControlUser=foyer-control` (the usual, so it may be left out), `Camera__ControlPassword=` only with a password of its own |
| Lumen | `COMPOSE_PROFILES=lumen`, `FEEDING_LITELLM_KEY=sk-<openssl rand -hex 24>`, `DEEPSEEK_API_KEY=…` | `Lumen__LiteLlm__BaseUrl=http://feeding-lumen:4000`, `Lumen__LiteLlm__ApiKey=` the same key, `Lumen__LiteLlm__DefaultModel=deepseek` |
| The room | | `Ecowitt__Enabled=true`, `Ecowitt__BaseUrl=http://<the sensors' gateway>` (without it nothing is read, and the log says so), `Ecowitt__NurseryChannel=1`, `Ecowitt__PollMinutes=5` |

Lumen's gateway takes about 1 GB of memory. Both profiles: `COMPOSE_PROFILES=camera,lumen`. The camera also needs UDP 3478 let through this machine's firewall. Feeding's own Lumen stays off until it's part of Foyer's (`docs/adr/0013`): `deploy/lumen.md` has how to turn that on.

**The camera away from home.** Over a VPN into the house the picture works as at home, and nothing below is needed. Otherwise it needs three things:

1. The page itself has to open there, which is for the proxy to allow. In `.env`, `FEEDING_CAMERA_HOST=<this machine's address at home>,<the address or name home has from outside>`. A name is better than a number, which the internet provider may change. It has to lead straight to the house: one behind a proxy, as Foyer's own may be, can't carry a picture.
2. On the router, forward UDP 3478 to this machine, on the same port. Only the picture goes that way. A stranger who finds the port gets nothing: each viewing has its own keys, which come from Foyer after signing in, and asking for one (8889) isn't published.
3. `docker compose up -d feeding-camera`, then try it on a phone with its Wi-Fi off.

If something else has 3478 on the router, forward another and set `FEEDING_CAMERA_PORT` to it: the port has to be the same all the way through. A low one, such as 5349, is best, as some routers stop pictures on high ports.

Whenever Foyer is restarted or updated, `docker compose restart feeding-camera` too: Foyer forgets which pictures it had begun, and one whose page has gone quiet would run until it's closed.

`feeding.env` holds a key and a password: `chmod 600`.

## Bringing the old app's records

The old app isn't changed by this. From the feeding repository on its own machine, `scripts/bring-to-foyer.sh <database> <file.sql.gz>` makes a file that replaces everything in the schema `feeding`, all of it or nothing, and prints its checksum and how many rows each table has.

**It can be a trial, or the move.** After a trial the old app is still the one to log in, and anything logged in Foyer's Feeding is replaced next time. For the move, first stop the old app, or what's logged in it after the file is made is left behind. **Once the family logs in Foyer, never bring a file in again.**

Before making the file, look in the old app for two medicines of one name. Here they count together, and neither's limits can be changed until one is deleted.

Here, beside `docker-compose.yml`:

1. Back up, and see that the backup can be read: `(umask 077; docker exec postgres pg_dump -U postgres -Fc foyer > foyer-before-feeding.dump) && docker exec -i postgres pg_restore -l < foyer-before-feeding.dump | tail -3`
2. `sha256sum <file.sql.gz>`: the same as the script printed
3. `docker compose stop foyer`
4. `gunzip -c <file.sql.gz> | docker exec -i postgres psql -U foyer -d foyer -q -v ON_ERROR_STOP=1`
5. Compare some counts with the script's: `docker exec postgres psql -U foyer -d foyer -c 'SELECT (SELECT count(*) FROM feeding."FeedingEntries") AS feeds, (SELECT count(*) FROM feeding."SleepSessions") AS sleeps, (SELECT count(*) FROM feeding."SolidFoodLogs") AS solids, (SELECT count(*) FROM feeding."MedicationDoses") AS doses'`. No such table means nothing was brought in, and what was there before still is.
6. `docker compose up -d`
7. Delete the file, once it's known to be right

## Going back

Every part gets its tables ready before Foyer answers, so if Feeding can't, none of them are there. To have the others back at once, leave it out: `FOYER_MODULES=foyer,mise,prospera,potager,tablinum` in `.env`, then `docker compose up -d`. Its records stay where they are.

To start Feeding afresh, with Foyer stopped: `docker exec postgres psql -U foyer -d foyer -c 'DROP SCHEMA feeding CASCADE'`, then bring a file in or start it empty. Don't restore the whole backup for Feeding's sake: the other parts would lose what they've recorded since.
