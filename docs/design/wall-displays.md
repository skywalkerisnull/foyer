# Pictures for displays on the wall: the plan

**Designed, not started.** 2 January 2027. What is decided and why is in [ADR-0031](../adr/0031-pictures-for-wall-displays.md). Implementation waits for the owner's word, as other feature work is paused.
"Tried" means run in a throwaway program that day. "Not confirmed" means just that, and [a list of them](#what-couldnt-be-confirmed) is near the end.

**What it is:** two displays, and layouts put together from ready-made widgets. Foyer draws; the display fetches, shows and sleeps.

```text
 display                                   proxy (ends TLS)            Foyer
   wake ── signed GET /v1/display/picture ──────►│──────────► whose address? which key? signature, time
        ◄── 304, max-age: nothing has changed ───│◄────────── same mark as the one it shows
        ◄── 200, the picture, max-age ───────────│◄────────── asks the parts, draws, packs
   draw if there's a picture, then sleep for max-age
```

## The pictures

| Today, upright | Month, upright |
|---|---|
| ![Today](wall-displays/today.png) | ![Month](wall-displays/month.png) |
| **Week, on its side** | **Today, when somebody is coming to look after the baby** |
| ![Week](wall-displays/week.png) | ![Today with a carer's code](wall-displays/carer.png) |

Everything in them is invented. They are 1200 by 1600 (or the other way), in the six inks as they roughly look.

Each is a layout (section 5), and these four come ready-made. A fifth, **Home**, has plots and readings of the house, and comes in the [second version](#what-comes-first):

![Home, with plots](wall-displays/home.png)

- **Today:** the day and date, the weather, then what's on (time, a bar in a colour, the title, a line of detail), dinner with when to start, the bins, and jobs with a box. The box is to look at: nothing can be ticked on a wall. What has finished drops off at the next update. A section
  with nothing in it isn't drawn. More than fits ends in "+3 more".
- **A QR code beside dinner** opens its recipe. It's the recipe's plain address, which asks for a sign-in, or, where an adult turned that on, a code that opens this one recipe until midnight. How it's made, found and ended, and its size, are in [ADR-0032](../adr/0032-short-lived-codes.md). The same code is
  drawn again all day, so it never causes a redraw.
- **Calendar, by month:** days gone are dotted, today's number is white on a red disc, bins are beside the date. Weeks start on the home's day (`IWeeks`).
- **Calendar, by week:** seven days from today, not from Monday, so it's never half past. Dinner is along the bottom.
- **A busy day in the month.** A day has room for about four short lines, and fewer in a month of six weeks. When there's more, the last line is **"+2 more"**: how many were left out. Nothing opens, as it's a wall; the rest is in Foyer. What lasts all day comes first, then by time, then jobs,
  so it's jobs that go first. What was hidden by a setting isn't counted, or the number would give it away.
- **A panel for a carer,** in a black line above everything else, only when a parent asked for it: a name they typed, "Scan with your phone", until when, and "For one phone. Another? Ask us." **Nothing of the child.** Its code is a handed-over one (ADR-0032). The panel goes at the first update after a phone has
  kept it, or when the time's up.
- **Two codes at most,** each with its words beside it. The carer's is bigger (9 pixels to a module, 50 mm) and in its line; the recipe's is 7 (39 mm). Between them is at least the width of the bigger one, so a phone held to read one doesn't have the other in view. Where there's no room, the recipe's gives way.
- **For visitors:** an appointment says only "Busy", with its time. No detail, no place.
- **The foot** says "Updated 9:00 am": when what it shows last changed. **Never when it will next be fetched, nor when it last was:** that would be another picture each time, so never a 304, and a redraw every hour. Both are on the display's page in Foyer. It also has the weather's credit whenever weather shows: Open-Meteo asks for it (ADR-0015).
- **Out of touch:** the last picture stays, and its foot says "From Sunday 6:00 am. Can't reach Foyer." in black on yellow. A battery that needs charging says "Battery low", white on red.
- **While being added:** "Add this display to Foyer", the QR code, the short code, "It works for 10 minutes. Press the button for another."
- **In Foyer,** each display has a page (`/displays/{id}`): when it was last updated, when it last asked and will next ask, and its battery; the picture as it is now; "Preview changes"; then its layouts and when each shows, "Anyone who visits can read it", "When it updates", and "Remove this display".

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

// Displays on the wall: small screens that fetch a picture from Foyer and show it. Adults look after them. How often each asks, and when
// it's quiet, are settings (SettingsService) with the display as their subject.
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

  // Changes its name or whose things it shows. Its layouts are DisplaySetupService's.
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

  // Draws a picture as a PNG: what the display would show now, or with a layout that isn't saved. A post, as it takes a layout. It changes nothing: a
  // QR code in it opens nothing unless the display has one out.
  // buf:lint:ignore RPC_RESPONSE_STANDARD_NAME
  rpc PreviewDisplay(PreviewDisplayRequest) returns (google.api.HttpBody) {
    option (google.api.http) = {
      post: "/v1/displays:preview"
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
  // The layout on it since the last fetch.
  string layout_id = 11;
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
  // The display whose home, people and model it's for. None: made-up contents, which is all an assistant gets.
  string display_id = 1;
  oneof of {
    // None of them is what it would show now.
    string layout_id = 2;
    DisplayLayout layout = 3;
  }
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

**Every hour through the day,** unless an adult picks otherwise. `max-age` is the time until the first of these:

- **the gap that was chosen.** Nobody can foresee an edit, so nothing ever makes it longer by day: what's changed on a phone is on the wall within it;
- **something about to change by itself:** a feed says when it next will (an event ends), or a rule is about to choose another layout. This only makes it sooner, and never under the 3 minutes a panel rests;
- **the quiet hours:** whatever would fall inside them waits for their end. So the new day is fetched at 5 am and not at midnight, a rule that begins at night is seen then too, and nothing flashes in a dark room.

| Setting | To begin with | Choices |
|---|---|---|
| During the day | Every hour | 30 minutes, 1, 2, 3 or 6 hours |
| Quiet | 10 pm to 5 am | any, or none |

Asking is cheap and redrawing isn't: most answers are a 304 and leave the screen alone. What each choice means for the battery is [below](#7-what-the-battery-gives). The page says it beside the choice, and that **hourly is best plugged in.**

- **Battery:** at 20% or less it's every 6 hours, whatever was chosen, and the picture says "Battery low". This is the one thing that lengthens the gap. At 5% it's once a day. An adult is told once, at 20% (a notification kind, `home.display_battery`).
- **Never sooner than 3 minutes** after a refresh, and at least one refresh a day: the panel wants both (below). The date changes daily, so the second needs nothing.
- Displays at one home don't all come at once: up to a minute is added, by the display's id.
- **Left out of touch** for a day, Foyer tells the adults. That's the only work due by itself (one `IDueWork`, ADR-0030). The picture is drawn when it's asked for and never ahead.

**The mark (`ETag`)** is a hash of what would be drawn and the version of the drawing, without the "Updated" time. Foyer keeps the mark of the last picture and the time it first had it, and draws that time. So an unchanged picture costs no drawing, and the clock alone never makes a new one. **A test:
two drawings an hour apart, with nothing changed, are the same bytes.**

**When a part doesn't answer,** a display that has a picture gets 304 and 15 minutes, for up to an hour: better an old picture than two refreshes. After that it's drawn without that part's islands, and the foot says "Some of this couldn't be read". A day that isn't read is never shown as free (ADR-0010).

### Assistants

**Tools:** the displays and their batteries; the set-up with the widgets, feeds and facts there are; check, preview, save and put back. Nearly all of it is one message.

- **The preview gives the picture itself,** as an image at half size, so an assistant sees what it made. It's drawn with made-up contents: an assistant can't see the home's calendar (ADR-0010), and a picture mustn't be the way round that.
- **Saving waits for a yes only when a wall would show more** (below), by the rule there is: `[AsksFirst(Says = …)]`, where `Says` answers with what more would be seen, or null. The yes is a signed-in adult's. Moving, hiding, resizing or a heading taken away go straight through.
- **Without a tool, each with its reason:** adding and removing a display take somebody in front of it; `GetDisplayPicture` is for displays alone. How often and the quiet hours are settings, which no assistant changes (ADR-0019). Picking which sensors may be shown is an adult's, as everything about Connections is (ADR-0009).

## 4. Pictures an e-ink panel can show

**Six inks, and every other colour from dots of them.** The panel holds one ink in each pixel. Side by side, and from a step away, they blend: blue dots on white are pale blue, red and yellow are orange. Something has to choose the dots before the panel gets the picture. **Foyer does,** and not the display, for three reasons: words can be kept out of it, it can be corrected for each panel, and the same picture always comes out the same, so an unchanged one is still a 304.

**Two layers:**

1. **Words, lines, symbols and codes** are whole ink, with soft edges off (`SKFontEdging.Alias`, `IsAntialias = false`). Never dots. **Tried:** text, circles and round corners came to 0 pixels outside the six; with soft edges on, 73,128.
2. **Fills** may be any colour, blended by spreading what's left over to the next pixels (Floyd–Steinberg), reckoned in light and not in the numbers of sRGB. A grey is blended from black and white alone, or it turns green. Words on a fill get a rim of plain paper 2 pixels wide.

**What the calendar does with it:** the next month has a pale tint and a thick line where it begins. Weekends are light grey and today is pale yellow. Each person or calendar has a colour of its own. Only pale fills go behind words, and a title is black on them.

**Settings,** for each display (ADR-0019):

| Setting | Choices | At first |
|---|---|---|
| `display.colour` | Full colour · Six plain inks · Greys · Black and white | Full colour |
| `display.dots` | Fine (1 pixel) · Coarse (2 pixels) | Fine |
| `display.tint` | Light · Normal · Strong | Normal |

Words and lines are always drawn at the panel's whole 1200 by 1600, whatever the dots are. Six plain inks is the calmest close up, and uses the pattern below for a tint. "Coarse" is for a panel where single pixels don't come out evenly.

### Checking the colours

The inks differ from one panel to the next and with the cold, and a room's light matters too. So each display keeps a **colour profile**: how each of the six inks really looks, how much a dot spreads, the thinnest whole line and the smallest readable words. Every display starts with its model's.

**By a photo.** "Check the colours", on the display's page, puts a test picture up. An adult takes a photo of it with their phone, with a sheet of white paper held beside the frame, and Foyer measures it:

1. **Find it.** Four marks in the corners say where the picture is. It's turned straight and every patch is found by its place. A photo that's blurred, cut off, too dark, or has shine on it is refused, with what to do about it.
2. **Take the light and the phone out of it.** A phone corrects colours by itself, and a room's light falls unevenly. The plain patches all over the picture show how the light falls. The sheet of paper says what white is. Every blend is measured against the whole inks **in the same photo**, so most of what a phone does to colours falls away.
3. **Work out the profile.** The whole patches give the six inks. The five rows from pale to full give how much dots spread. The mixed patches check both. The lines give the thinnest that's whole.
4. **Look again.** The same picture goes up with the correction, and a second photo says how much closer it came. If it's no closer, the old profile stays. Two rounds at most, as each takes the wall about half a minute.

Then the calendar is shown, to keep or put back.

- **Plain arithmetic, no model and nobody else.** The marks and patches have known places, so nothing has to be recognised. The photo goes only to Foyer, is measured in memory and isn't kept: a photo of a kitchen wall is the home's own. Its file is read as any other picture sent in, with its size limited and where it was taken thrown away.
- **What paper can't settle:** paper isn't quite white, and phones differ, so the inks come out close and not exact. How the blends sit against the inks comes out well, and that's what the eye sees.
- **Without a camera,** or if the photo won't do, the same is asked by eye: which of three patches looks most like its name, where a row stops looking like plain paper, which line is whole. What can be read from across the room is always asked, as a photo can't say.
- Lines and words only ever get thicker or larger than this section's least, never smaller. It changes that display alone. A second display starts from the first one's profile if they're the same model, and can be measured by itself.

The profile is fields of `Display` (`DisplayColours`), measured with `MeasureDisplayColours` (the photo), changed by hand with `UpdateDisplayColours`, and the picture is put up with `ShowTestPicture`; the draft in section 3 gains both when it's built.

**To find out on the real panel:** the inks' true colours, how far a dot spreads, whether single pixels are even, how the blend looks from half a metre and from two, and whether a picture full of dots takes longer to change or leaves more of the last one behind.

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
- **In "Six plain inks" a tint is a pattern:** 2-pixel dots, 4 apart. Words on it stand on white.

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

**Plots** (second version), as in the picture of Home:

- **No legend.** Each line has its name and its last value at its end, moved apart when they'd touch.
- **Told apart without colour:** the first is whole, the second in long dashes, the third in dots, all 7 pixels wide. Then red, blue and black as well. **Never a yellow line:** yellow is only a fill, with a black edge, as in the bars. A forecast goes on from "now" in thin dashes, without the dot.
- **Three dotted lines across at most,** at round numbers, and four times along the bottom. The highest bar has its number.
- **A gap in the readings is a gap in the line.** It's never joined up.

**What the panel needs:**

| | Source |
|---|---|
| 3 minutes between refreshes, at least one a day, sleep in between | Waveshare, for its panel of this size and ink |
| 0 to 40 °C to work. Colours are off when it's cold | Waveshare; Seeed says 0 to 40 °C |
| 19 to 30 seconds for a refresh, longer in the cold, flashing through the colours | Waveshare 19 s, the driver's author 25 to 30 |
| Ghosting: every refresh is a full one, which clears what was there. Nothing more is planned | The driver has no partial refresh |
| How many refreshes it lasts | **Not confirmed.** At 8 a day it's about 3,000 a year |

The display doesn't refresh outside 0 to 40 °C; it keeps what it has and says so at its next fetch. Put away for months, it should be left white.

**Tests:** every picture, for made-up homes (an empty day, a very full one, six weeks, long words, a part missing, each way up), has no pixel outside the six and no text under the sizes. Each is compared with one kept in the repository, pixel for pixel, on one kind of machine, and a change writes both side by side.
One packed file is used by both repositories' tests.

## 5. What is shown

**Three things, kept apart:**

- **A feed** is data that a part offers, by name: `home.calendar`, `mise.dinner`, `tablinum.bins`. It has a shape, such as timed things or readings. It says what a visitor will see, whether that's sensitive, and when it next changes.
- **A widget** is Foyer's, and draws one shape, small, normal or large: `agenda`, `month`, `reading`. It takes any feed of its shape, so a part with a new feed needs no new drawing.
- **A layout** is where they go: a few areas with islands in them. An island is a widget, its feed, and a few options.

**And each display has a list of layouts with when each shows.** It all changes in Foyer, without touching the display or its firmware: what's saved is on the wall at the next fetch.

Each display also has:

| | To begin with |
|---|---|
| Its layouts | Today, always |
| Whose things | Everyone's |
| What may be seen on it | What the adult who chose the layouts said yes to |
| "Show private events as Busy" | On. Off, they're left out altogether. **Neither shows them in full** |
| How often, and the quiet hours | Every hour, quiet from 10 pm to 5 am |

The last two are settings (ADR-0019), from household down to subject, with the display as the subject. New is that the shell has subjects, as today only parts do. The rest are records: they name things of the home, and a yes is an agreement, which ADR-0019 keeps out of settings.

### The set-up is one message

`DisplaySetup` holds the layouts and each display's list. Its JSON is what the API speaks anyway. YAML is the same message for people to read, bring in and take out: one schema, one check, no second format. It's turned into JSON and read by protobuf's own reader, which refuses a field it doesn't know. (YamlDotNet, MIT; up to 64 KB, and no anchors,
aliases or tags.) Widgets, feeds and sizes are plain words in it and not enums, so that the YAML reads well and a part can add a feed without a new contract. The check holds them to the lists.

```proto
syntax = "proto3";

package foyer.home.v1;

import "google/api/annotations.proto";
import "google/protobuf/timestamp.proto";

option csharp_namespace = "Foyer.Contracts.Home.V1";

// What displays on the wall show: layouts of widgets, and when each display shows which. It holds nothing of the home but names somebody typed.
service DisplaySetupService {
  // The home's own, the ready-made layouts, and the widgets, feeds and facts there are just now. An earlier version when one is named.
  rpc GetDisplaySetup(GetDisplaySetupRequest) returns (GetDisplaySetupResponse) {
    option (google.api.http) = {get: "/v1/display-setup"};
  }

  // Says what's wrong with one, by island, and what more would be seen on which display. It changes nothing.
  rpc CheckDisplaySetup(CheckDisplaySetupRequest) returns (CheckDisplaySetupResponse) {
    option (google.api.http) = {
      post: "/v1/display-setup:check"
      body: "*"
    };
  }

  // Saves the layouts and displays that are in it, all or none. Those that aren't in it stay as they were. INVALID_ARGUMENT names the island.
  rpc SaveDisplaySetup(SaveDisplaySetupRequest) returns (SaveDisplaySetupResponse) {
    option (google.api.http) = {
      post: "/v1/display-setup"
      body: "*"
    };
  }

  // Makes an earlier version the newest again, whole. The last 20 are kept.
  rpc PutBackDisplaySetup(PutBackDisplaySetupRequest) returns (PutBackDisplaySetupResponse) {
    option (google.api.http) = {
      post: "/v1/display-setup:putBack"
      body: "*"
    };
  }

  // Home Assistant's sensors: those that were picked, and with all, those that could be. Adults only.
  rpc ListDisplaySensors(ListDisplaySensorsRequest) returns (ListDisplaySensorsResponse) {
    option (google.api.http) = {get: "/v1/display-sensors"};
  }

  // Picks one, or changes how it's shown. One that tells a visitor too much needs allow_telling.
  rpc SaveDisplaySensor(SaveDisplaySensorRequest) returns (SaveDisplaySensorResponse) {
    option (google.api.http) = {
      put: "/v1/display-sensors/{sensor.id}"
      body: "*"
    };
  }

  // No display shows it from its next fetch on.
  rpc DeleteDisplaySensor(DeleteDisplaySensorRequest) returns (DeleteDisplaySensorResponse) {
    option (google.api.http) = {delete: "/v1/display-sensors/{id}"};
  }
}

message DisplaySetup {
  repeated DisplayShows displays = 1;
  repeated DisplayLayout layouts = 2;
}

message DisplayShows {
  // The display's short name, made when it was added: "hall".
  string display = 1;
  // The first whose conditions hold is shown. The last has none, so there's always one. 10 at most.
  repeated DisplayRule shows = 2;
}

message DisplayRule {
  // The id of a layout: the home's or a ready-made one.
  string layout = 1;
  DisplayWhen when = 2;
}

// Everything that's given has to hold. There's no "or": that's another rule.
message DisplayWhen {
  // "17:00", in the home's time. Until may be the earlier of the two, past midnight.
  string from = 1;
  string until = 2;
  // mon, tue, wed, thu, fri, sat, sun. None is every day.
  repeated string days = 3;
  // One that a part offers, like "tablinum.bins_tonight".
  string fact = 4;
  DisplayReading reading = 5;
}

// By what would be shown of it, so it doesn't flip to and fro. No reading, and it doesn't hold.
message DisplayReading {
  // One that was picked.
  string sensor = 1;
  oneof than {
    double above = 2;
    double below = 3;
    // The word it shows, like "Open".
    string is = 4;
  }
}

message DisplayLayout {
  // Small letters, digits and hyphens. A ready-made one's can't be taken.
  string id = 1;
  // 1 to 60 characters.
  string name = 2;
  // On its side. Upright without it. All of a display's layouts are the same way up.
  bool sideways = 3;
  // Across the whole width, its islands side by side: two at most.
  DisplayArea top = 4;
  // Side by side under the top, each with its islands one under another. Main alone is the whole width.
  DisplayArea left = 5;
  DisplayArea main = 6;
  DisplayArea right = 7;
}

message DisplayArea {
  repeated DisplayIsland islands = 1;
  // Its share of the width, 1 to 6. None is 1.
  int32 width = 2;
}

message DisplayIsland {
  // One of the widgets, like "agenda".
  string widget = 1;
  // Of the widget's shape. Month and week take several.
  repeated DisplayFeed feeds = 2;
  // Up to 40 characters. Empty is the widget's own, such as "Put out tonight".
  string heading = 3;
  // small, normal or large. None is normal.
  string size = 4;
  // 1 to 20. None is the widget's own.
  int32 most_lines = 5;
  // The smaller line under each: where, or what to bring.
  bool details = 6;
  // A widget's own, where it has any. The date's are day, month and week.
  string style = 7;
  // Dinner's QR code.
  DisplayCode code = 8;
  // Kept in the layout and not drawn.
  bool hidden = 9;
  // With nothing to show, it says so. Without this it gives up its space.
  bool keep_space = 10;
}

message DisplayFeed {
  // Like "tablinum.bins".
  string feed = 1;
  // 1 to 7. None is today alone. A month and a week know their own.
  int32 days = 2;
  // Only these of it, by the ids the feed gives: which sensors.
  repeated string only = 3;
}

message DisplayCode {
  // Opens it without signing in, where an adult allowed that on this display. Else it asks for a sign-in, and the words say so.
  bool without_sign_in = 1;
  // midnight, or noon the next day. None is midnight.
  string ends = 2;
}

message DisplayWidget {
  string id = 1;
  string name = 2;
  // The shape of the feeds it takes, or none.
  string shape = 3;
  // The fields of DisplayIsland it uses, beyond those that all have.
  repeated string options = 4;
}

message DisplayFeedKind {
  string id = 1;
  string name = 2;
  string shape = 3;
  // What will be seen, like "The name and day, never the amount".
  string shows = 4;
  bool sensitive = 5;
  // What "only" may name.
  repeated DisplayChoice choices = 6;
}

message DisplayChoice {
  string id = 1;
  string name = 2;
}

message DisplayProblem {
  // Which, like "layouts[0].main.islands[2]".
  string where = 1;
  string problem = 2;
}

message DisplayShowsMore {
  string display = 1;
  // In words, like "Bills: the name and day, never the amount".
  repeated string shows = 2;
}

message GetDisplaySetupRequest {
  int32 version = 1;
}

message GetDisplaySetupResponse {
  DisplaySetup setup = 1;
  // The same as YAML.
  string yaml = 2;
  int32 version = 3;
  google.protobuf.Timestamp save_time = 4;
  repeated DisplayLayout ready_made = 5;
  repeated DisplayWidget widgets = 6;
  repeated DisplayFeedKind feeds = 7;
  repeated DisplayChoice facts = 8;
}

message CheckDisplaySetupRequest {
  oneof of {
    DisplaySetup setup = 1;
    string yaml = 2;
  }
}

message CheckDisplaySetupResponse {
  // What it was read as.
  DisplaySetup setup = 1;
  repeated DisplayProblem problems = 2;
  repeated DisplayShowsMore shows_more = 3;
}

message SaveDisplaySetupRequest {
  oneof of {
    DisplaySetup setup = 1;
    string yaml = 2;
  }
  // Layouts to take away. Refused for one that a display lists.
  repeated string remove_layout_ids = 3;
  // The version it was made from. ABORTED when somebody saved since.
  int32 from_version = 4;
  // An adult has been told what more will be seen, and said yes. Without it, FAILED_PRECONDITION says what it is.
  bool allow_more = 5;
}

message SaveDisplaySetupResponse {
  DisplaySetup setup = 1;
  int32 version = 2;
}

message PutBackDisplaySetupRequest {
  int32 version = 1;
  bool allow_more = 2;
}

message PutBackDisplaySetupResponse {
  DisplaySetup setup = 1;
  int32 version = 2;
}

message DisplaySensor {
  // What layouts call it, like "side-gate".
  string id = 1;
  // Home Assistant's name for it, like "binary_sensor.side_gate".
  string entity = 2;
  // What's shown, up to 40 characters.
  string name = 3;
  // How far it has to move before it's drawn again, in its own unit. It's rounded to this as well.
  optional double step = 4;
  // For how many hours a number is believed.
  optional int32 believed_hours = 5;
  // For one that's on or off: the two words.
  string on_word = 6;
  string off_word = 7;
  // A lock, a door, an alarm, movement, who's home, or one that doesn't say.
  bool tells_too_much = 8;
}

message ListDisplaySensorsRequest {
  bool all = 1;
}

message ListDisplaySensorsResponse {
  repeated DisplaySensor sensors = 1;
}

message SaveDisplaySensorRequest {
  DisplaySensor sensor = 1;
  bool allow_telling = 2;
}

message SaveDisplaySensorResponse {
  DisplaySensor sensor = 1;
}

message DeleteDisplaySensorRequest {
  string id = 1;
}

message DeleteDisplaySensorResponse {}
```

### An example

One display, two layouts and a rule. On weekday evenings the hall shows tomorrow's day and a few readings from Home Assistant; otherwise Today.

```yaml
displays:
  - display: hall
    shows:
      - layout: evening
        when: {from: "18:00", until: "22:00", days: [mon, tue, wed, thu, fri]}
      - layout: our-today
layouts:
  - id: our-today
    name: Our today
    top:
      islands:
        - widget: date
        - widget: weather
          feeds: [{feed: home.weather}]
    main:
      islands:
        - widget: agenda
          heading: On today
          mostLines: 6
          details: true
          feeds: [{feed: home.calendar}]
        - widget: dinner
          feeds: [{feed: mise.dinner}]
          code: {withoutSignIn: true}
        - widget: bins
          feeds: [{feed: tablinum.bins}]
        - widget: checklist
          heading: To do
          mostLines: 6
          feeds: [{feed: tablinum.jobs}, {feed: potager.jobs}]
  - id: evening
    name: Evening
    top:
      islands:
        - widget: date
    main:
      islands:
        - widget: agenda
          heading: Until tomorrow night
          feeds: [{feed: home.calendar, days: 2}]
        - widget: reading
          heading: Around the house
          feeds: [{feed: home.sensors, only: [hot-water, side-gate]}]
        - widget: bins
          keepSpace: true
          feeds: [{feed: tablinum.bins, days: 2}]
```

**`our-today` is the picture at the top, island for island.** Checked by hand against the mock-up's sizes: the top takes 237 pixels from the margin at 48; a heading 85; an event 114; dinner with its code 269; the bins 124; a job 62. With three events and two jobs that ends at 1,488, and the foot begins at 1,540. So everything in the picture is there, in
its place, with room for no fourth event. The ready-made Today is the same but for `withoutSignIn`, which starts off. Nothing has drawn it yet.

### Layouts

**The simplest grid that makes them all:** a top across the whole width, and under it one to three areas side by side, each with a share of the width and its islands one under another. Upright Today and Month are the top and `main`. The week on its side is the top and one wide island. Three islands on its side is `main` with one and `right` with two. Home is
`main` at 5 and `right` at 2. What it can't do is an island across two areas lower down. Nothing here needs that, and named areas in a grid of cells would be a second thing to learn and to check.

**Small on purpose.** No coordinates, fonts, colours, HTML, scripts or outside addresses. Foyer draws each widget, so whatever a layout says, the picture keeps the rules in section 4. The foot isn't an island: "Updated" and the weather's credit are always there.

**Ready-made,** each a YAML file in the repository: **Today, Month, Week** and **Nanny night**, which is Today with the carer's panel first and no jobs (in both ways up). They're used as they are, or copied and changed. A new version of Foyer may improve them, and never touches a copy.

**When it's too much:**

- An island with nothing to show gives up its space, unless it says `keepSpace`.
- Each first gets its least: its heading and one line. Then, from the first to the last, each gets lines up to its most. So what's left out is from the end, and an island that had more says "+3 more". **Nothing is shrunk** below its size.
- A layout in which the islands can't all have their least is refused as it's saved, with which and why: "To do doesn't fit: it needs 147 pixels and 52 are left. Take an island out, or make one smaller."
- A month or a week needs most of the page, and says so the same way.

### Which layout, and when

- **The first rule that holds wins,** and the last has no condition. A rule can ask for a time of day, days of the week, one fact and one reading, and all that it asks must hold. Nothing else: no "or", no sums. That's another rule.
- **Facts** are a few yes-or-no things that parts offer: to begin with `tablinum.bins_tonight`, and `home.carer` (somebody is coming, and no phone has the code yet).
- **The next fetch is never later than a time or a fact would change the layout,** if that's known ahead. A reading can't be foreseen, so a rule on one is seen within the gap. Quiet hours still hold.
- **Nanny night needs no rule.** When a parent ticks a display for a carer, it shows there, unless the layout due then has the carer's panel itself.
- **A fact nobody can answer, or a reading that's missing, doesn't hold,** so the next rule is tried.

### What may be seen

**It's kept apart from how it's arranged.** For each display Foyer keeps a list of what an adult said yes to: the feeds, with and without their details, each sensor, and codes that need no sign-in.

- **Anything not on the list isn't drawn,** whatever a layout says: one brought in, put back, or changed for another display that shares it. A code falls back to asking for a sign-in.
- **On the page,** pressing Save is the yes, after: "The hall display will also show: bills (the name and day, never the amount). Anyone in the room can read it, and it stays on the screen when the power is off." An assistant waits for the same words to be answered.
- A rule counts as showing whatever its layout has, whenever it might apply. Showing less never asks.

### Where it's kept

**One document for a home,** and a row for each of its last 20 versions: `home.display_setups` (home, version, who, when, the message as JSON).

| | Tables for layouts, islands, feeds, displays' rules and conditions | **One document** |
|---|---|---|
| A new option | A migration, a column and its mapping, beside the field in the proto | The field in the proto |
| Putting a version back | Copies in five tables | The row |
| Asked from inside by a query | Possible, and nothing wants it | No |
| Checked | By the database, in part | By the same check as every way in, at saving and again as it's read |

This **departs from ARCH-020** (no JSON as a schema). The schema is the proto, which `buf breaking` keeps readable, and the document is always read and written whole. What it costs: putting a version back puts back every display's, and the page says what will change. We'd think again if something has to be asked across homes. What was said yes to, and the sensors that were
picked, are rows in tables of their own (`home.display_allowed`, `home.display_sensors`): they guard something, and aren't put back with a version.

### The page

**It does the ordinary things without a file:** pick a layout for a display, turn its islands on and off, move them up and down, choose its times and days, see it, save, put back. Each is a plain form. YAML is behind "As a file".

### Whose, and which calendars

- **Whose things** is kept with the display and isn't in the set-up: it names people.
- **Which calendars** is their owners' say, not the display's. Each calendar has "On displays": nothing, only when I'm busy, or everything. It's for all the home's displays, can't be more than is shared with the home, and begins as "only when I'm busy". An adult who adds a display is shown their own calendars and asked.
  So another's appointments aren't on the wall because somebody else put up a screen.
- **The language of time** and the day weeks start on are the home's. A display has no person.

### What a part does

It lists its feeds and facts in `ModuleInfo`, and answers for them. It never draws.

```csharp
/// <param name="Id">The part's id and a name, "tablinum.bins". Layouts keep it, so it never changes.</param>
/// <param name="Shows">What a visitor will see: "The name and day, never the amount".</param>
/// <param name="Sensitive">Needs an adult's yes in words of its own.</param>
public sealed record Feed(string Id, string Name, string Shows, FeedShape Shape, bool Sensitive = false);
public sealed record Fact(string Id, string Name);

public enum FeedShape { Times, ToDo, Readings }

/// <summary>What a part gives to displays on the wall, where visitors see it. It's asked for the home and not for a person: give only what any visitor may read.</summary>
public interface IFeeds
{
    string Module { get; }
    Task<FeedAnswer?> GetAsync(string feed, FeedQuestion question, CancellationToken ct);
    /// <summary>Whether it's so now, and when that next changes, if that's known.</summary>
    Task<(bool So, DateTimeOffset? Changes)?> IsAsync(string fact, CancellationToken ct);
}

public sealed record FeedQuestion(DateOnly First, DateOnly Last, IReadOnlyList<string> Only);
/// <param name="Changes">When this next changes by itself. Null when nobody knows.</param>
public sealed record FeedAnswer(IReadOnlyList<Timed> Times, IReadOnlyList<ToDo> ToDo, IReadOnlyList<HouseReading> Readings, DateTimeOffset? Changes);
public sealed record Timed(DateOnly Day, TimeOnly? Time, TimeOnly? Until, string Title, string Detail, Guid? PersonId = null, IReadOnlyList<HomeBin>? Bins = null, string? Path = null, CodeFor? Opens = null);
public sealed record ToDo(string Title, DateOnly? Due = null, Guid? PersonId = null);
/// <param name="Sign">One of Foyer's small drawings, such as "sun". One it doesn't know isn't drawn.</param>
public sealed record HouseReading(string Name, string Value, string Unit = "", string Detail = "", string? Sign = null, DateTimeOffset? At = null, bool Missing = false);
```

- `Path` is the thing's page, for a QR code that asks for a sign-in. `Opens` is the kind and id a code may open (ADR-0032), if the part offers it as an open one: never a handed-over code. A carer's panel isn't from a part's feed: it comes from the code's row, which says which displays and from when.
- `IDates` can't serve: it's asked as a person, with their token, and there's none here. The front asks at `/{id}/_parts/feeds` with a proof that one of Foyer's own containers is asking (as `OwnCall`), which names the home and the feed, and lasts a minute. The part answers only that.
- **Foyer knows no part by name.** It knows shapes. A feed that isn't wanted isn't asked. One that isn't there takes only its island, and a layout that names it stays good.
- **Sensitive is a part's own word for its feeds, and a test checks** that every feed of a part that keeps nothing on a device (`KeepsNothing`) is one.

### Home Assistant

**By the connection there is** (ADR-0009): the shell's own `HomeAssistantLink`, which the weather uses. The token stays on the server, and only `GET` is used. A display or a code never switches anything, and `MaySend` already refuses it. One feed, `home.sensors`, in the shape of readings.

- **An adult picks each sensor first,** on the displays' page, from Home Assistant's own list. Until then nothing of it is offered to a layout or an assistant. For each: a name to show, a short id, and the three things below. 20 at most.
- **What can be picked:** sensors with a number and a unit, and things that are on or off, open or closed, locked or not, home or away. Not cameras, and not anything that holds free text.
- **Locks, doors and gates, alarms, movement, and who's home ask again** as they're picked: "Anyone in the room can read whether the side gate is open. Show it?" So does an on or off thing that doesn't say what it is. They're sensitive on each display as well.
- **On and off in words,** by what the thing says it is: "Open" and "Closed", "Locked", "Away". An adult can type their own two. Beside it, since when.
- **It has to move to be drawn again.** Rounding alone isn't enough: 21.4 and 21.6 would flip for ever. So a new reading is taken only when it's at least a step away from the one that's shown, and then it's rounded. To begin with a step is 1 °C, 5% or 0.5 kW, and otherwise an adult gives one. So the wall can be up to a step out, and a wandering sensor costs
  nothing. The reading shown is kept for the sensor, so two displays agree.
- **Never an old number as if it were now.** A number is believed for 3 hours from when Home Assistant last heard it (`last_reported`, as the weather does, or `last_updated` where there's none), or as long as an adult says. After that the island says "No reading since 6:00 am" and shows no number. The words don't change, so it's drawn once. On and off things often report only when they
  change, so they're believed until Home Assistant says "unavailable". A sensor that dies without a word is not noticed, and the page says so where one is picked.
- **Not connected, or not answering:** its islands go and the rest is drawn. First the old picture stays for up to an hour, as for any part.
- **Asked for** one sensor at a time and five at once, for 5 seconds altogether, and only those that the layout or its rules name.

### Plots

**A second version, and the first thing in it.** They're worth having, and nothing in the first version waits for them. They need the sensors first, two widgets with the hardest drawing here, and a redraw every hour, which we'd rather measure on the real panel before promising. The feed's shape is settled now, so nothing has to be changed for it:

- **A series:** one to three lines, each with a name; one unit for all; a span, where "now" is, and a value for each whole hour (each day, for a week). After "now" it's a forecast.
- **Two widgets:** `line` (temperatures) and `bars` (solar, hour by hour, one series). Section 4 says how they're drawn.
- **It moves on by whole hours.** The last point is the last hour that ended, and the feed says that it next changes at the next one. So a line may be up to an hour behind the reading beside it.

| Span | From where | What it costs |
|---|---|---|
| Today, last 24 hours | `GET /api/history/period/{from}` with `minimal_response` and `no_attributes`, which Foyer uses for the weather today. Any person's token that may see the sensor | Each change the sensor made, added up by Foyer with the same sums as the weather's: the value at the hour, the mean, or the rise of a counter. One that reports every 10 seconds is 8,640 a day, about 0.7 MB. Ended hours are kept in memory, so later only the last hour is asked for |
| Last 7 days | `recorder.get_statistics`, by day, for sensors with a state class. It's an action and not a page to read: a `POST` with `?return_response`. Home Assistant's REST API has no other way, and only an **administrator's** token may | Seven rows for each. History would do for 7 days (10 are kept, unless set otherwise), but that's about 5 MB for such a sensor |
| A forecast | Foyer's own weather, which also has the hours that were | Nothing new |

- **So the first two spans come first.** `recorder.get_statistics` only reads, but it would be the second service that Foyer may call, and ADR-0009 says there's one. That's the owner's to agree to when 7 days is built.
- **Any part may give a series.** The weather's own record is the first: outside temperature with its forecast, without Home Assistant.

### What comes first

| | First version | Second | When somebody wants it |
|---|---|---|---|
| Shapes | Timed things, to do, readings | A series | A short text, a picture (it needs dots to look like more than six inks), a code |
| Widgets | date, weather, agenda, month, week, dinner, bins, checklist, reading, carer | line, bars | note (typed words), code by itself |
| Feeds | home.calendar, home.weather, home.sensors, mise.dinner, tablinum.bins, tablinum.jobs, potager.jobs | home.weather by the hour, home.sensors by the hour | 7 days; bills, feeding and health, each with its part |
| Facts | home.carer, tablinum.bins_tonight | | others, as parts offer them |
| Layouts | Today, Month, Week, Nanny night | Home | |

**Later: data from an address of its own.** Not at first. To be safe it would need: an adult to add the address; `https` and `SafeHttp`, which reaches only public ones; an answer in one of the shapes above and nothing else, as JSON, up to 64 KB, in 5 seconds; its words taken as plain words, of limited length; no picture and no address in it; asked by the server at its own pace
and not by each display; any key encrypted as the connections' are; and a yes on each display, as it's somebody else who decides what the wall says.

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
| The button pressed again and again | It asks at once, every time up to 20 an hour. A new picture waits until the panel has rested its 3 minutes |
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
- Seven quiet hours a night, and a guess at how many of the day's answers are a new picture.

| During the day | Asks a day | New pictures a day | By our sums | By Seeed's |
|---|---|---|---|---|
| Every 30 minutes | 34 | 10 | 5 months | 2 months |
| **Every hour** | 17 | 8 | 7 months | 3 months |
| Every 2 hours | 9 | 6 | 9 months | 4 months |
| Every 3 hours | 6 | 5 | 11 months | 4½ months |
| Every 6 hours | 3 | 3 | 17 months | 7 months |

| *With a plot:* every hour | 17 | 17 | 4 months | 1½ months |
| *With a plot:* every 3 hours | 6 | 6 | 10 months | 4 months |

**A plot is a new picture at every whole hour,** so it costs the most and never gets a 304 by day. It moves on by whole hours only, so asking every 30 minutes draws it no more often. Nor does a reading that wanders redraw anything, as it has to move by a set amount.

**Plugged in by USB-C is what we recommend for hourly, and for any plot,** and then none of this matters. On the battery it works too, with a charge a few times a year. The month picture changes less than Today, so it lasts longer.

A battery also runs down by itself, so a year is the most to hope for. What costs is new pictures, more than fetches. That's why 304 matters and the clock isn't on the picture.

**To be measured** with a power meter in the first firmware work: asleep; a fetch with 304; one with a picture. Three figures settle the table. If sleep is ten times the guess, everything is under 5 months.

## 8. How it fits what's under way

- **Homes kept apart (ADR-0028):** a display belongs to one home. Its tables have `household_id` and the policy from the start if it's built after step 10, or the column if before. The signed address says the home; no new question is asked before the home is known.
- **What's due (ADR-0030):** one job, for a display that's gone quiet.
- **Accounts (ADR-0029):** a display isn't an account, has no membership and no person. Its scheme opens one method, and nothing else in Foyer takes it.
- **Moving home (ADR-0027):** displays move with the home. Nothing to do.
- **Order:** Foyer's issues and the firmware's can go side by side once the signed request and the packed picture are fixed by shared test files. The firmware's first issue is the one that finds out what we don't know, and can be done before any of it.

## What couldn't be confirmed

| | |
|---|---|
| Home Assistant's history of one sensor | Foyer reads it so already, for the weather. How much a very talkative sensor sends in a day is our sum, not measured |
| The panel's own data sheet | Not found. The T133A01 name and two controllers come from ESPHome and the driver, which agree. Refresh limits are Waveshare's, for its own 13.3-inch panel |
| Pins | The same in ESPHome and the driver: clock 7, data 9, select 10 and 2, data/command 11, reset 38, busy 13, power 12. From Seeed's ESPHome page: battery 1 (switched on by 21), buttons 3, 4 and 5, buzzer 45, light 48, sensors on 19 and 20. No schematic was seen |
| Current asleep, and for a refresh | No figure from Seeed |
| Whether it can tell it's on USB | Not found. So an adult picks how often by hand |
| Whether the clock chip (PCF8563) keeps time with the battery flat | Not found. Taken as no |
| Secure boot and flash encryption on a bought board | Seeed says nothing. That the fuses are unburnt is to be read with `espefuse` (it only looks) before anything else |
| PSA keys kept in storage encrypted by the HMAC scheme | Each is documented; the two together weren't tried |
| The driver on ESP-IDF 6.1 | It says 5.5 or newer |
| The inks' true colours | The contrast table and every blend use rough ones, until "Check the colours" |
| Seeed's factory image | "Full Flash" in its Firmware Hub. Its licence and whether the file can be kept weren't found |

## Sources

- Home Assistant: [REST API](https://contributors.home-assistant.io/core/internals/rest-api/) (states, history), [`recorder.get_statistics`](https://www.home-assistant.io/actions/recorder.get_statistics/), [recorder](https://www.home-assistant.io/integrations/recorder/), [sensors and their statistics](https://contributors.home-assistant.io/core/entities/sensor/)
Read 2 January 2027.

- Seeed: [getting started with the E1004](https://wiki.seeedstudio.com/getting_started_with_reterminal_e1004/), [ESPHome cookbook](https://wiki.seeedstudio.com/reterminal_e10xx_with_esphome_advanced/), [overview](https://wiki.seeedstudio.com/reterminal_e10xx_main_page/), [Seeed_GFX](https://github.com/Seeed-Studio/Seeed_GFX)
- The panel: [driver](https://components.espressif.com/components/cleishm/idfxx_epaper_el133uf1) and [its example for the E1004](https://components.espressif.com/components/cleishm/idfxx_epaper_el133uf1/examples/e1004_demo), [ESPHome's `t133a01.py`](https://github.com/esphome/esphome/blob/dev/esphome/components/epaper_spi/models/t133a01.py), [Waveshare's manual](https://www.waveshare.com/wiki/13.3inch_e-Paper_HAT+_(E)_Manual)
- Espressif: [Digital Signature](https://docs.espressif.com/projects/esp-idf/en/stable/esp32s3/api-reference/peripherals/ds.html), [NVS encryption](https://docs.espressif.com/projects/esp-idf/en/stable/esp32s3/api-reference/storage/nvs_encryption.html), [secure boot](https://docs.espressif.com/projects/esp-idf/en/stable/esp32s3/security/secure-boot-v2.html), [certificate bundle](https://docs.espressif.com/projects/esp-idf/en/stable/esp32s3/api-reference/protocols/esp_crt_bundle.html)
- [Cloudflare on Cache-Control](https://developers.cloudflare.com/cache/concepts/cache-control/), [NSign](https://www.nuget.org/packages/NSign.SignatureProviders)
- RFC 9421 (message signatures), 7638 (thumbprints), 8628 (signing in on a device), 9449 (DPoP), 9111 (caching): from memory, but for the signature, which was tried
