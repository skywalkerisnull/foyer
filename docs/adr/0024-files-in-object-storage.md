# ADR-0024: Files go where whoever hosts Foyer says

1 January 2027. Built for photos on Mise's recipes ([Mise's ADR-0015](../mise/adr/0015-photos-on-recipes.md)). Adds to [ADR-0001](0001-modules-run-whole-or-split.md) and [ADR-0019](0019-settings-cascade.md).

## Context

Recipes have photos now, and other parts will want files too. Pictures in PostgreSQL's own tables make every backup bigger and are hard to get out again later. Homes differ: one has a small server and a disk, one has object storage already, one pays for a cloud's,
one wants a single thing to back up. Where files are is hard to change once there are many, so the choice has to be there from the start.

## Decision

- **One interface, `IFiles`** in the shared library: put, open, remove. A part asks for its own (`[FromKeyedServices("mise")] IFiles`), under its own id, and can't name another's. It isn't given a list of what's there: its rows say that. A name is small letters, digits,
  hyphens and single dots, with slashes between, so that it means the same in every store and never leaves its folder.
- **A file is in its home's folder** ([ADR-0028](0028-homes-kept-apart.md)): `homes/{home}/{part}/{name}`, put there by Foyer and never by the part, which asks for `{name}` as before. Files there before are under `{part}/{name}` and stay there; they're the first home's, and no other's. For one release its new files go there too, so that the version before finds them.
- **Four stores, chosen by one variable,** `Files__Store`. The same tests are run on each.

  | Store | What it needs | How it's backed up | Choose it when |
  |---|---|---|---|
  | `volume` (usual) | A Docker volume, or a folder that belongs to uid 1654 | Copy the volume | Foyer runs on one server at home |
  | `s3` | An address, two keys and a bucket: SeaweedFS (in `docker-compose.yml`), MinIO, Garage, R2, AWS | The store's own copy, or `rclone` | You have one already, or parts run on several servers |
  | `azure` | A storage account in Azure | Azure's own | The rest of what you have is in Azure |
  | `database` | Nothing | It's in the database's backup | You want one thing to back up, and don't mind that it grows |

- **Only the server's files say which,** never a page: the wrong one, chosen in a hurry, would lose every picture from sight. The keys are never logged, shown or put in an error. What a store says went wrong is told by its code alone.
  The address is the operator's own and mostly a private one, so `SafeHttp`, which is for addresses people type, isn't used for it.
- **Foyer never needs a store to start or to be ready.** With none that can be used, photos aren't offered, the log says which variable is wrong, and Running Foyer says it too. When one doesn't answer, everything else works, a recipe is shown without its picture, and adding one says that it can't be kept just now.
- **Always through Foyer's own addresses,** with the sign-in checked. No links that open a file by themselves, and never a public bucket.
- **The file first, then its row.** A file whose row fails is removed. When a row goes, its files are written down in the part's own table (`files_to_remove`) in the same transaction, and are removed 30 days later (`home.files_kept`): a backup of the database brought back within that time still finds them.
  A few times a day the store is held against the rows. What no row names is written down as well, from that day, and goes the same way: a server that stopped between the two leaves nothing behind for good.
- **The store carries a mark of whose it is:** `foyer-mark.txt`, beside the folders of files, so no part can write it. It holds an id that the home's database made once and that is in every backup of it. It's read before every tidy and each minute.

  | In the store | What Foyer does |
  |---|---|
  | This home's mark | Everything above |
  | Nothing at all | Marks it |
  | Files and no mark, and its rows name one of them | Marks it: it was just copied to, or restored |
  | Files and no mark, and its rows name none | Adds nothing, writes nothing down, removes nothing, and Running Foyer says so |
  | Another's mark | The same |

  `files claim` says that they are this Foyer's after all. In a store that isn't its own a photo can still be shown, but none is added: the owner would take it for one that nothing names.
- **Changing it** is `files copy --from volume --to s3`, a command of the image. It checks each file by its size and its sum, deletes nothing and can be run again. It marks the new store before the first file, leaves the old one's mark where it is, and refuses a store with another's files in it. Running Foyer says how many files the rows name that aren't in the store in use, and names the command.
- **Two packages,** both allowing sale: AWSSDK.S3 (Apache-2.0) and Azure.Storage.Blobs (MIT). With what they bring they add about 6.6 MB to the image, 2.4 MB as it's downloaded: S3's are 2.5 and 0.8 of that. Azure's stays at 12.29, as 12.30 brings all of Apache Arrow for lists Foyer never asks for.

## Consequences

- **A backup is two things now, and three with the keys:** the database, then the files, in that order. A file is there before its row and stays after it, so files copied after the database are never too few.
- **A store is one Foyer's,** and Foyer makes sure of it by the mark. Should somebody lose the database and start on an empty one, no photo can be added until they say whose the files are.
- **The mark can't tell a database from its copy.** Both have the id. A second Foyer tried out on a backup, beside the one it came from, needs a store of its own.
- A copy, a check or the database store holds no more than one file at a time. The database store holds that file in memory.
- With a container for each part, all of them are given the same `Files__` variables. Only the container a part runs in opens that part's files.
- SeaweedFS as it comes keeps seven volumes for each bucket, up to its size limit each, and says how it's used to its makers. `docker-compose.yml` has it keep one small one and tell nobody: an empty bucket takes 0.2 MB, and five photos 2.4 MB.

## Revisit when

- Something is kept that's too big to hold in memory, or is watched as it's fetched, such as a film: then a part of a file has to be asked for.
- What's in other parts' tables, such as Tablinum's papers and cook help's photos, is worth moving. Those are encrypted, and would have to stay so.
- A home has more than one household: then a file's name needs whose it is.
