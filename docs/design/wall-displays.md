# Pictures for displays on the wall: the plan

**Designed, not started.** 2 January 2027. What is decided and why is in [ADR-0031](../adr/0031-pictures-for-wall-displays.md). Implementation waits for the owner's word, as other feature work is paused.
"Tried" means run in a throwaway program that day. "Not confirmed" means just that, and [a list of them](#what-couldnt-be-confirmed) is near the end.

**What it is:** two displays and two kinds of picture. Foyer draws; the display fetches, shows and sleeps.

```text
 display                                   proxy (ends TLS)            Foyer
   wake ── signed GET /v1/display/picture ──────►│──────────► whose address? which key? signature, time
        ◄── 304, max-age: nothing has changed ───│◄────────── same mark as the one it shows
        ◄── 200, the picture, max-age ───────────│◄────────── asks the parts, draws, packs
   draw if there's a picture, then sleep for max-age
```

## The pictures

| Today, upright | Month, upright | Week, on its side |
|---|---|---|
| ![Today](wall-displays/today.png) | ![Month](wall-displays/month.png) | ![Week](wall-displays/week.png) |

Everything in them is invented. They are 1200 by 1600 (or the other way), in the six inks as they roughly look.

- **Today:** the day and date, the weather, then what's on (time, a bar in a colour, the title, a line of detail), dinner with when to start, the bins, and jobs with a box. The box is to look at: nothing can be ticked on a wall. What's over is left out at the next fetch. A section
  with nothing in it isn't drawn. More than fits ends in "+3 more".
- **A QR code beside dinner** opens its recipe. It's the recipe's plain address, which asks for a sign-in, or, where an adult turned that on, a code that opens this one recipe until midnight. How it's made, found and ended, and its size, are in [ADR-0032](../adr/0032-short-lived-codes.md). The same code is
  drawn again all day, so it never causes a redraw.
- **Calendar, by month:** days gone are dotted, today's number is white on a red disc, bins are beside the date. Weeks start on the home's day (`IWeeks`).
- **Calendar, by week:** seven days from today, not from Monday, so it's never half past. Dinner is along the bottom.
- **A busy day in the month.** A day has room for about four short lines, and fewer in a month of six weeks. When there's more, the last line is **"+2 more"**: how many were left out. Nothing opens, as it's a wall; the rest is in Foyer. What lasts all day comes first, then by time, then jobs,
  so it's jobs that go first. What was hidden by a setting isn't counted, or the number would give it away.
- **For visitors:** an appointment says only "Busy", with its time. No detail, no place.
- **The foot** says when it was drawn, and the weather's credit whenever weather shows: Open-Meteo asks for it (ADR-0015).
- **Out of touch:** the last picture stays, and its foot says "From Sunday 6:00 am. Can't reach Foyer." in black on yellow. A battery that needs charging says "Battery low", white on red.
- **While being added:** "Add this display to Foyer", the QR code, the short code, "It works for 10 minutes. Press the button for another."
- **In Foyer,** each display has a page (`/displays/{id}`): when it last fetched, when it's next due and its battery; the picture as it is now; "Preview changes"; then "What it shows", "What's on it", "Anyone who visits can read it", "When it updates", and "Remove this display".

## 1. The display's own identity

### The request

```text
GET /v1/display/picture?battery_percent=82&temperature=21.5&firmware=1.0.0&signal=-61 HTTP/1.1
Host: home.example
If-None-Match: "pTg1…"
Signature-Input: d=("@method" "@authority" "@path" "@query");created=1799539200;keyid="3Zk…";alg="ecdsa-p256-sha256";tag="foyer-display"
Signature: d=:MEQ…:
```

- **Standard throughout:** RFC 9421, with its `ecdsa-p256-sha256`. `keyid` is the key's thumbprint (RFC 7638), so neither side hands out a name.
- **What's signed** is where it's going, what's asked and all it reports. `If-None-Match` isn't: proxies may rewrite it (`W/"…"`), and the most a changed one does is send a picture twice or not at all. There's no body.
- **On the server:** [NSign](https://github.com/Unisys/NSign) 1.2.10 (MIT, released 31 December 2026), for that one path, with a verifier of ours that looks up the key. Behind it is .NET's `ECDsa`. If NSign is ever left, the four lines that are signed are easy to put together ourselves, and the cryptography was never NSign's.
- **On the display:** the PSA Crypto interface of ESP-IDF, `psa_sign_message` with P-256 and SHA-256, which gives the 64 bytes the RFC asks for.

**Tried:** a request signed by OpenSSL, checked by NSign in ASP.NET Core 11. It was accepted. Refused: a changed query, an unknown key, one an hour old, one an hour ahead, the same one twice, the path left unsigned, no signature. NSign by itself has no rule for
"once only" or "not ahead of time", so those two are ours to write.

### The rules on the server, in order

1. **The address says which home** (ADR-0028), before the database is asked anything of a home's. It's in what's signed, so a request for one home is no use at another. Alone, there's one home.
2. The ordinary limit for an address that isn't signed in.
3. The key is looked up in that home. With none, a fixed one stands in, so the work is the same.
4. The signature, its tag, and that all four things are signed.
5. **Its time is within five minutes of ours, either way, and later than the last taken from this display.** The last is one number in the display's row, changed in one statement ("set it where it's smaller"), so two containers can't both take the same request. No store of used numbers is needed.
6. At most 20 pictures an hour for a display, else 429 with `Retry-After`.

**Every refusal in 3 to 5 leaves by one door:** 401, the same body, the same headers. It needs a test, as it isn't so by itself: when tried, NSign's 401 was empty and transcoding's had a JSON body, which told a stranger that a key was known. Foyer counts refusals and logs no key.

### What could go wrong

| | |
|---|---|
| **Somebody reads the traffic or a log** | They have a signature that was used already. The proxy that ends TLS also sees the picture, as it sees every page of Foyer |
| **The clock is wrong,** after a flat battery | The display asks a time server (SNTP) first. It never goes back before its firmware was built or the last time it knew. After a 401 it takes the time from the answer's `Date`, which came over TLS, and tries once more |
| **Time servers are blocked** | It can't check a certificate's dates, so it doesn't connect. It says "Can't reach Foyer", and the set-up page says why |
| **The key wears out** | It doesn't. It has no end date, as it never travels and is easily replaced. A new one is made each time the display is set up, and Foyer offers "Put this in place of Kitchen", which keeps its settings. There's no changing by itself: an answer lost halfway would lock the display out |
| **It's removed** | At once: the next request isn't given a picture of the home. For 30 days Foyer keeps its public key, marked removed, and a request it truly signed is answered with a picture that says "This display isn't connected to Foyer any more". After that it's a stranger |
| **It's stolen** | See below |
| **Foyer's certificate comes from another authority** | The display trusts Mozilla's list, which Espressif ships with ESP-IDF, not one authority. A new list comes with a firmware update. One left off for years may need its firmware put on by USB. A certificate made at home isn't supported |
| **Foyer's address changes** (ADR-0028) | The old one answers 308 for 90 days. The display follows once, over https, signs for the new address, and keeps it when that gave a picture |

### A stolen display

- **It still shows its last picture, and has it in memory.** Nothing can call that back. That is the reason for what a wall leaves out.
- **Remove it in Foyer,** and it gets nothing more, and a recipe's code on it ends.
- **Its key and the Wi-Fi password** are in the chip's storage, encrypted with a key burnt into the chip (NVS encryption, the HMAC scheme). Reading the flash chip alone gives nothing. But somebody who puts firmware of their own on it can have the chip open it. Only secure boot with flash encryption stops
  that. So: **put displays on the guest Wi-Fi.** They need the internet, not the home's network.
- **Secure boot and flash encryption are off.** They burn fuses that can't be unburnt, lock the board to our signing key for good, and end going back to Seeed's firmware. The price is too high for a picture that visitors may read.

### Why not the chip's Digital Signature unit

The ESP32-S3 has one, for RSA up to 4096 bits. It has none for elliptic curves (ESP-IDF 6.1.1, `soc_caps.h`). With it even the display's own program never sees the key. But our display would have to make the RSA key in software first, signatures are six times as long, and a thief with the display can have it sign
anyway. P-256 in encrypted storage uses one of the six key blocks as well, and is simpler. What's sent would only change in `alg`, so it can be changed later.

## 2. Adding a display

There's no keyboard, and each change of the screen takes about half a minute. So the phone does the talking, and the screen changes three times.

1. **First start, or both page buttons held:** the display opens a Wi-Fi network of its own. Its screen shows the name, a password made up that moment, and a QR code that joins it. One must see the screen to get on. It closes after 10 minutes.
2. **The phone joins and gets one small page** from the display: which Wi-Fi, its password, and Foyer's address (`home.example`, https only). The display tries both while the phone waits, and the page says what's wrong. What's typed goes over the encrypted network between phone and display, and nowhere else.
3. **The display makes its key,** closes its network, and shows the second QR code: `https://home.example/displays/add?key=…` with the whole public key in it, and the short code, like "KTRM 4827".
4. **An adult scans it** with a phone that's signed in to Foyer. Foyer asks: "Add this display? Its screen must show **KTRM 4827**." They name it and press Add.
5. **The display asks every 10 seconds** for its picture, with the ordinary request. The first one that isn't refused is its first picture.

- **The short code** is worked out from the key by both sides (four letters and four digits from its SHA-256). It's there for the eyes. The QR code carries the key itself, so nobody can swap one key for another that has the same code.
- **A stranger can't begin it.** An unknown display gets 401, and leaves no row, queue or message in Foyer.
- **A stranger could send an adult such a link.** So opening it adds nothing: it takes a press, by an adult, under a sentence that says to look at the screen in front of them. Who they are is asked again when that was long ago (ADR-0029), and the home's other adults are told that a display was added.
- **Added and never seen within 10 minutes,** it's dropped again. The button makes a new key, and so a new code.
- **With no camera,** the display's own page in step 2 also gives the link, to copy.

## 3. The API

Proto first, as ADR-0002. This is a draft, and lives here until it's built. `buf build` takes it. For `buf lint` its file goes on the list in `buf.yaml` of those that answer with `HttpBody`, as the others do.

```proto
syntax = "proto3";

package foyer.home.v1;

import "google/api/annotations.proto";
import "google/api/httpbody.proto";
import "google/protobuf/timestamp.proto";

option csharp_namespace = "Foyer.Contracts.Home.V1";

// Displays on the wall: small screens that fetch a picture from Foyer and show it. Adults look after them. The choices for each are settings
// (SettingsService) with the display as their subject.
service DisplayService {
  rpc ListDisplays(ListDisplaysRequest) returns (ListDisplaysResponse) {
    option (google.api.http) = {get: "/v1/displays"};
  }

  // Adds the display that holds this key. It has to fetch its first picture within 10 minutes, or it's dropped again. ALREADY_EXISTS when this home has it.
  rpc AddDisplay(AddDisplayRequest) returns (AddDisplayResponse) {
    option (google.api.http) = {
      post: "/v1/displays"
      body: "*"
      response_body: "display"
    };
  }

  // Changes its name or whose things it shows.
  rpc UpdateDisplay(UpdateDisplayRequest) returns (UpdateDisplayResponse) {
    option (google.api.http) = {
      patch: "/v1/displays/{id}"
      body: "*"
      response_body: "display"
    };
  }

  // Removes it. From now on it's only told that it isn't connected.
  rpc DeleteDisplay(DeleteDisplayRequest) returns (DeleteDisplayResponse) {
    option (google.api.http) = {delete: "/v1/displays/{id}"};
  }

  // Draws its picture as a PNG: as it would be now, or with other settings that aren't saved. A post, as it takes settings. It changes nothing: a QR code in it opens
  // nothing unless the display has one out.
  // buf:lint:ignore RPC_RESPONSE_STANDARD_NAME
  rpc PreviewDisplay(PreviewDisplayRequest) returns (google.api.HttpBody) {
    option (google.api.http) = {
      post: "/v1/displays/{id}:preview"
      body: "*"
    };
  }

  // The picture for the display that asks. Only for a display, by its signature (RFC 9421), and never for a person's token. Cache-Control's max-age says
  // when to ask again. 304 when it shows this already (If-None-Match). Every refusal is the same UNAUTHENTICATED.
  // buf:lint:ignore RPC_RESPONSE_STANDARD_NAME
  rpc GetDisplayPicture(GetDisplayPictureRequest) returns (google.api.HttpBody) {
    option (google.api.http) = {get: "/v1/display/picture"};
  }
}

// What a display is made of: its size, its inks and how its picture is packed.
enum DisplayModel {
  DISPLAY_MODEL_UNSPECIFIED = 0;
  // Seeed reTerminal E1004: 1200 by 1600, black, white, yellow, red, blue and green.
  DISPLAY_MODEL_RETERMINAL_E1004 = 1;
}

message Display {
  string id = 1;
  string name = 2;
  DisplayModel model = 3;
  // Whose things it shows. None is everyone's. What's nobody's in particular is always there.
  repeated string person_ids = 4;
  // What it last said of itself. Left out until it has fetched, or when it can't tell.
  google.protobuf.Timestamp last_fetch_time = 5;
  google.protobuf.Timestamp next_fetch_time = 6;
  optional int32 battery_percent = 7;
  // In degrees Celsius, inside its case.
  optional float temperature = 8;
  string firmware = 9;
  // Wi-Fi, in dBm.
  optional int32 signal = 10;
}

message ListDisplaysRequest {}

message ListDisplaysResponse {
  repeated Display displays = 1;
}

message AddDisplayRequest {
  // Its public key, from its QR code: the 64 bytes of a P-256 point (x, then y), in base64url.
  string public_key = 1;
  // 1 to 60 characters.
  string name = 2;
  DisplayModel model = 3;
  // One of this home's that it takes the place of, with its settings. That one's key stops working.
  string replaces_id = 4;
}

message AddDisplayResponse {
  Display display = 1;
}

message UpdateDisplayRequest {
  string id = 1;
  optional string name = 2;
  // Left out, they stay. Given with none in it, it's everyone.
  DisplayPeople people = 3;
}

message DisplayPeople {
  repeated string person_ids = 1;
}

message UpdateDisplayResponse {
  Display display = 1;
}

message DeleteDisplayRequest {
  string id = 1;
}

message DeleteDisplayResponse {}

message PreviewDisplayRequest {
  string id = 1;
  // Settings to try, by id, as SettingsService takes them. None draws it as it's set.
  map<string, string> settings = 2;
}

message GetDisplayPictureRequest {
  // All of it is optional, and out of range is taken as not said: a broken sensor must not cost the picture.
  optional int32 battery_percent = 1;
  optional float temperature = 2;
  string firmware = 3;
  optional int32 signal = 4;
}
```

And one field on a calendar, for its owner alone: `CalendarSharing on_displays` in `Calendar` and `UpdateCalendarRequest`, never more than `sharing`.

### Does transcoding do it?

**Yes, tried on ASP.NET Core 11.0.1,** the version here:

- `HttpBody` sends the bytes and the content type as they are. `ETag` and `Cache-Control` are set on the request's `HttpContext`, as `GetRecipePhotoFile` does.
- **Without `ContentLength` set in the handler it's sent in chunks.** The display wants to know the size first, so it's set.
- **304 needs three lines in the handler.** Setting `StatusCode` alone is undone by transcoding, which answered 200 with nothing in it. Setting it as the headers go out sends a 304, but transcoding then writes its empty body and an error is logged. With `Response.Body` set to `Stream.Null` first, it's a clean 304 and no error.
  A test holds it there, as an update of ASP.NET Core could change it.

So **no route is written by hand.** The display is known by an authentication scheme of its own, on that one method. Were native gRPC ever wanted, the same method serves it.

Proxies leave it alone: `private, no-transform`. At Cloudflare, "Browser Cache TTL" has to respect existing headers, or it rewrites `max-age`, and its checks for robots must not stand in front of this path. That goes in the notes for whoever hosts Foyer.

### When to come back

`max-age` is the time until the first of these, but no sooner than the shortest gap:

- **the picture would change by itself:** something on it ends, or a new day begins;
- **the longest gap,** as nobody can foresee an edit;
- **the end of the quiet hours,** for whatever falls inside them. So the new day is fetched at 5 am and not at midnight, and nothing flashes in a dark room.

| Setting | To begin with | From, to |
|---|---|---|
| At most every | 1 hour | 30 minutes, 6 hours |
| At least every | 3 hours | 1 hour, 12 hours |
| Quiet | 10 pm to 5 am | any, or none |

- **Battery:** at 20% or less the longest gap is used for everything and the picture says "Battery low". At 5% it's once a day. An adult is told once, at 20% (a notification kind, `home.display_battery`).
- **Never sooner than 3 minutes** after a refresh, and at least one refresh a day: the panel wants both (below). The date changes daily, so the second needs nothing.
- Displays at one home don't all come at once: up to a minute is added, by the display's id.
- **Left out of touch** for a day, Foyer tells the adults. That's the only work due by itself (one `IDueWork`, ADR-0030). The picture is drawn when it's asked for and never ahead.

**The mark (`ETag`)** is a hash of what would be drawn and the version of the drawing, without the "Drawn" time. So an unchanged picture costs no drawing, and the clock alone never makes a new one.

**When a part doesn't answer,** a display that has a picture gets 304 and 15 minutes, for up to an hour: better an old picture than two refreshes. After that it's drawn without that part's lines, and the foot says "Some of this couldn't be read". A day that isn't read is never shown as free (ADR-0010).

### Assistants

One tool, for `ListDisplays`: "is the kitchen display's battery low?". The rest are on the list of methods without one, with the reason: adding and removing take somebody at the display, settings are never an assistant's to change (ADR-0019), a preview is a picture and says nothing the calendar's own tools wouldn't,
and `GetDisplayPicture` is for displays alone.

## 4. Pictures an e-ink panel can show

**Six inks and nothing between.** Each pixel is one of them. Skia draws with soft edges off (`SKFontEdging.Alias`, `IsAntialias = false`) on a plain canvas of 1200 by 1600. **Tried:** text, circles and round corners came to 0 pixels outside the six. With soft edges on, 73,128. Drawing and packing took 0.2 s and 8 MB, so one is drawn at a time.

**How dark they are against each other,** reckoned from the colours of the mock-ups. Those are rough figures for these inks, so it's to be looked at on the real panel:

| | white | black | yellow |
|---|---|---|---|
| **black** | 13.7 | | 12.2 |
| **green** | 6.4 | 2.1 | 5.7 |
| **red** | 5.7 | 2.4 | 5.1 |
| **blue** | 5.4 | 2.5 | 4.8 |
| **yellow** | **1.1** | 12.2 | |

- Text is black, white, or black on yellow. On white, coloured text is never smaller than 40 pixels. **Never** yellow on white, a colour on black but yellow and white, or red, green and blue on one another (1.0 to 1.2).
- Yellow is always inside a black line.
- **Colour is never the only sign.** Red and blue look the same to some, and the same to all in a poor light. An entry has its words, today is also named at the top, and a bin has its name. In the month there's no room for a name, so the small bin carries its first letter (the mock-up doesn't yet).
- **A tint is a pattern:** 2-pixel dots, 4 apart. Words on it stand on white.

**Sizes,** at 150 pixels to the inch (reckoned from 1200 by 1600 on 13.3 inches):

| | At least | About | Read from |
|---|---|---|---|
| The foot, and a line in the month | 25 px | 4 mm | 1 m |
| A detail | 31 px | 5 mm | 1.5 m |
| A title in Today | 46 px | 8 mm | 2 to 3 m |
| The date | 100 px | 17 mm | across the room |

The thinnest line is 2 pixels, one that divides sections 5. Small text is bold: thin strokes break without soft edges. The distances are judgement, and are looked at on the wall before the sizes are fixed.

**Packed for the panel:** 4 bits a pixel, left pixel in the high half, row by row from the top: 600 bytes a row, 960,000 in all. Black 0, white 1, yellow 2, red 3, blue 5, green 6. A picture on its side is turned by Foyer, so the display never knows. The driver gives each of the panel's two controllers its half.

After the picture come **two strips, already drawn**: "From Sunday 6:00 am. Can't reach Foyer." and "Battery low", each with its place and size (x, y, width, height, as 16-bit numbers) and then its pixels. To use one the display copies it over the picture. So it never writes a word about the home and needs no time zone, font or language for it.

**PNG** is the same pixels with the inks' rough colours, for the page in Foyer. Size, inks and packing belong to the model (`DisplayModel`). Another make is another model, and might well take PNG. None is built for now.

**What the panel needs:**

| | Source |
|---|---|
| 3 minutes between refreshes, at least one a day, sleep in between | Waveshare, for its panel of this size and ink |
| 0 to 40 °C to work. Colours are off when it's cold | Waveshare; Seeed says 0 to 40 °C |
| 19 to 30 seconds for a refresh, longer in the cold, flashing through the colours | Waveshare 19 s, the driver's author 25 to 30 |
| Ghosting: every refresh is a full one, which clears what was there. Nothing more is planned | The driver has no partial refresh |
| How many refreshes it lasts | **Not confirmed.** At 4 to 6 a day it's about 2,000 a year |

The display doesn't refresh outside 0 to 40 °C; it keeps what it has and says so at its next fetch. Put away for months, it should be left white.

**Tests:** every picture, for made-up homes (an empty day, a very full one, six weeks, long words, a part missing, each way up), has no pixel outside the six and no text under the sizes. Each is compared with one kept in the repository, pixel for pixel, on one kind of machine, and a change writes both side by side.
One packed file is used by both repositories' tests.

## 5. What is shown

**Each display has its own choices, and the home's are where they start.** They're settings (ADR-0019), from household down to subject, and a display is a subject, as a child is. New is that the shell has subjects, as today only parts do.

| | To begin with |
|---|---|
| Picture: today, month or week | Today |
| Which way up | Upright, and the week on its side |
| People's calendars | On |
| `{part}.on_displays`, and one for each kind a part names: dinner, bins, jobs | On, but for what's sensitive |
| Weather | On |
| "Code for tonight's recipe", which opens without signing in (ADR-0032) | Off: the QR code is there and asks for a sign-in |
| ... and when it ends | Midnight |
| "Show private events as Busy" | On. Off, they're left out altogether. **Neither shows them in full** |
| Bills; feeding and health | Off |
| The times above | As above |

- **Whose things** is kept with the display and isn't a setting: it names people.
- **Which calendars** is their owners' say, not the display's. Each calendar has "On displays": nothing, only when I'm busy, or everything. It's for all the home's displays, can't be more than is shared with the home, and begins as "only when I'm busy". An adult who adds a display is shown their own calendars and asked.
  So another's appointments aren't on the wall because somebody else put up a screen.
- **The language of time** and the day weeks start on are the home's. A display has no person.

**What a part does.** It lists its kinds in `ModuleInfo`, each with a name, a line that says what will be seen ("The name and day, never the amount") and whether it's sensitive, which starts it off. And it registers one thing:

```csharp
/// <summary>What a part may put on a display on the wall, where visitors see it. It's asked for the home and not for a person: give only what any visitor may read.</summary>
public interface IForDisplays
{
    string Module { get; }
    /// <param name="kinds">Only these, by their ids. What's off is never asked for.</param>
    Task<IReadOnlyList<DisplayItem>> GetAsync(DateOnly first, DateOnly last, IReadOnlyCollection<string> kinds, CancellationToken ct);
}

public sealed record DisplayItem(DateOnly Day, TimeOnly? Time, TimeOnly? Until, string Title, string Detail, DisplaySection Section, string Kind, Guid? PersonId = null, IReadOnlyList<HomeBin>? Bins = null, string? Path = null, CodeFor? Opens = null);

public enum DisplaySection { On, Meal, Bins, ToDo }
```

- `Path` is the thing's page, for a QR code that asks for a sign-in. `Opens` is the kind and id a code may open (ADR-0032), if the part offers it as an open one: never a handed-over code.
- `IDates` can't serve: it's asked as a person, with their token, and there's none here. The front asks at `/{id}/_parts/display` with a proof that one of Foyer's own containers is asking (as `OwnCall`), which names the home, the part and the kinds, and lasts a minute. The part answers only that.
- **Foyer knows no part by name.** It knows sections. One that's off isn't asked, one that isn't there takes its own lines, and the page lists whatever parts declare.
- **Sensitive is a part's own word for its kinds, and a test checks** that every kind of a part that keeps nothing on a device (`KeepsNothing`) starts off.
- Money, feeding and health needn't be built in the first go. The switch appears when the part has something behind it.
- **When an adult turns a sensitive one on,** the page says: "Anyone in the room can read it, and it stays on the screen when the power is off."

**Removing it, or turning something off, doesn't change the wall until the next fetch.** The page says when that is, and that the display's button does it now.

## 6. The firmware

A repository of its own, `foyer-display`, public, under the same licence as Foyer (PolyForm Noncommercial 1.0.0).

**ESP-IDF, and not Arduino.** What matters here is ESP-IDF's: P-256 through PSA, encrypted storage, signed updates with a way back, the list of authorities, deep sleep. Arduino would put a layer over it, and its panel library (Seeed_GFX) is a collection of licences made for drawing, which we don't do. Version 6.1 if the driver
builds with it, else 5.5.

**What it uses:** the panel driver [`idfxx_epaper_el133uf1`](https://components.espressif.com/components/cleishm/idfxx_epaper_el133uf1) (Apache-2.0, has an example for this very board, by one author: pinned, and read before use), Espressif's `qrcode`, and ESP-IDF (Apache-2.0). Apache parts may go in a work under our licence, with their notices kept.
ESPHome's C++ is GPLv3: read for facts, never copied from.

**The loop:**

1. Wake by the clock or the button. Read the battery and temperature.
2. Join the Wi-Fi, on the channel that worked last. Set the clock if it was lost.
3. The signed GET, with the mark of what's shown.
4. 304: nothing. 200: check the length and that each pixel is one of the six, save it, draw it.
5. Sleep for `max-age`, kept between 3 minutes and 24 hours whatever was said.

| What goes wrong | What it does |
|---|---|
| No Wi-Fi, no answer, a bad certificate, 5xx | Tries again after 15, 30 and 60 minutes, then every 3 hours. At the third failure it draws the last picture once more with "Can't reach Foyer". The next good answer clears it, 304 too |
| 401 | Sets its clock from the answer and tries once more. Then as above. It never wipes itself for a 401: that could be a fault of ours |
| 429 | Does as `Retry-After` says |
| A picture it can't read | As no answer |
| A battery nearly flat | At 20%, Foyer's picture says so. At 3% it draws the "Battery low" strip and sleeps until it's charged. The picture stays |
| The button pressed again and again | One fetch in 3 minutes |
| Put on another Wi-Fi | Both page buttons held: set up afresh, with a new key |

**Updates over the air:** once a week, in the quiet hours and above 50% battery, it looks at this repository's latest release at an address built in. An image is taken only if it's signed with our key (ESP-IDF's signed app images, RSA-3072, which needs no secure boot) and newer. It starts once on trial: if it can't fetch a picture, the one
before is put back. Foyer has no part in this but to show the version. The signing key is never in the repository.

**One build for any Foyer:** the address, Wi-Fi and key are typed or made on the display, and no home's name, address or key is in the code.

**Tests without a display:** what decides (the loop, gaps, what's signed, the code, reading a picture, strips) is plain C++ with the clock, network and panel behind interfaces, and runs on any computer in CI. One test checks a signature against the vectors Foyer's tests use too. Espressif's QEMU starts the image. The rest is a short list done by hand on a
real display before a release.

**First putting it on:** by USB-C, with `esptool` or a page that does it from the browser. Seeed's firmware is replaced. **To put it back:** Seeed's [Firmware Hub](https://wiki.seeedstudio.com/getting_started_with_reterminal_e1004/), "Full Flash", which wipes the lot. Before the first time, save the board's whole flash with `esptool read_flash` all the same.

## 7. What the battery gives

An estimate. **Nobody was found to have measured this board asleep,** and that decides the long end.

- 5,000 mAh, of which 4,000 are taken as usable.
- Asleep: 0.1 mA, a guess. 2.4 mAh a day.
- A fetch: 6 seconds at 150 mA, 0.25 mAh.
- A new picture: 30 seconds of a panel at 0.5 W (Waveshare's "under 0.5 W"), the chip waiting, and 960 KB to fetch: 1.5 mAh.
- Or, by Seeed: "up to 6 months" at four a day leaves about 5 mAh for each. That's the cautious column.
- Seven quiet hours a night.

| Fetches | A day | New pictures a day | By our sums | By Seeed's |
|---|---|---|---|---|
| Hourly | 17 | 6 | 8 months | 3½ months |
| Every 3 hours | 6 | 4 | 13 months | 5½ months |
| Every 6 hours | 3 | 3 | 17 months | 7 months |

A battery also runs down by itself, so a year is the most to hope for. What costs is new pictures, more than fetches. That's why 304 matters and the clock isn't on the picture.

**To be measured** with a power meter in the first firmware work: asleep; a fetch with 304; one with a picture. Three figures settle the table. If sleep is ten times the guess, everything is under 5 months. **On USB-C** none of it matters, and "At least every" can be an hour.

## 8. How it fits what's under way

- **Homes kept apart (ADR-0028):** a display belongs to one home. Its tables have `household_id` and the policy from the start if it's built after step 10, or the column if before. The signed address says the home; no new question is asked before the home is known.
- **What's due (ADR-0030):** one job, for a display that's gone quiet.
- **Accounts (ADR-0029):** a display isn't an account, has no membership and no person. Its scheme opens one method, and nothing else in Foyer takes it.
- **Moving home (ADR-0027):** displays move with the home. Nothing to do.
- **Order:** Foyer's issues and the firmware's can go side by side once the signed request and the packed picture are fixed by shared test files. The firmware's first issue is the one that finds out what we don't know, and can be done before any of it.

## What couldn't be confirmed

| | |
|---|---|
| The panel's own data sheet | Not found. The T133A01 name and two controllers come from ESPHome and the driver, which agree. Refresh limits are Waveshare's, for its own 13.3-inch panel |
| Pins | The same in ESPHome and the driver: clock 7, data 9, select 10 and 2, data/command 11, reset 38, busy 13, power 12. From Seeed's ESPHome page: battery 1 (switched on by 21), buttons 3, 4 and 5, buzzer 45, light 48, sensors on 19 and 20. No schematic was seen |
| Current asleep, and for a refresh | No figure from Seeed |
| Whether it can tell it's on USB | Not found. So an adult sets the gap by hand |
| Whether the clock chip (PCF8563) keeps time with the battery flat | Not found. Taken as no |
| Secure boot and flash encryption on a bought board | Seeed says nothing. That the fuses are unburnt is to be read with `espefuse` (it only looks) before anything else |
| PSA keys kept in storage encrypted by the HMAC scheme | Each is documented; the two together weren't tried |
| The driver on ESP-IDF 6.1 | It says 5.5 or newer |
| The inks' true colours | The contrast table uses rough ones |
| Seeed's factory image | "Full Flash" in its Firmware Hub. Its licence and whether the file can be kept weren't found |

## Sources

Read 2 January 2027.

- Seeed: [getting started with the E1004](https://wiki.seeedstudio.com/getting_started_with_reterminal_e1004/), [ESPHome cookbook](https://wiki.seeedstudio.com/reterminal_e10xx_with_esphome_advanced/), [overview](https://wiki.seeedstudio.com/reterminal_e10xx_main_page/), [Seeed_GFX](https://github.com/Seeed-Studio/Seeed_GFX)
- The panel: [driver](https://components.espressif.com/components/cleishm/idfxx_epaper_el133uf1) and [its example for the E1004](https://components.espressif.com/components/cleishm/idfxx_epaper_el133uf1/examples/e1004_demo), [ESPHome's `t133a01.py`](https://github.com/esphome/esphome/blob/dev/esphome/components/epaper_spi/models/t133a01.py), [Waveshare's manual](https://www.waveshare.com/wiki/13.3inch_e-Paper_HAT+_(E)_Manual)
- Espressif: [Digital Signature](https://docs.espressif.com/projects/esp-idf/en/stable/esp32s3/api-reference/peripherals/ds.html), [NVS encryption](https://docs.espressif.com/projects/esp-idf/en/stable/esp32s3/api-reference/storage/nvs_encryption.html), [secure boot](https://docs.espressif.com/projects/esp-idf/en/stable/esp32s3/security/secure-boot-v2.html), [certificate bundle](https://docs.espressif.com/projects/esp-idf/en/stable/esp32s3/api-reference/protocols/esp_crt_bundle.html)
- [Cloudflare on Cache-Control](https://developers.cloudflare.com/cache/concepts/cache-control/), [NSign](https://www.nuget.org/packages/NSign.SignatureProviders)
- RFC 9421 (message signatures), 7638 (thumbprints), 8628 (signing in on a device), 9449 (DPoP), 9111 (caching): from memory, but for the signature, which was tried
