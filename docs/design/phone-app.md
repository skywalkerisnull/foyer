# A phone app: the plan

**Planned, not started.** 2 January 2027. Nothing here is built, and nothing should be until whoever owns Foyer says so.

Foyer is already on phones as a home-screen app. This is what a real one, for Android and iPhone, would add, how it would be made, and in what order.

## What it's for

1. **Notifications that can be relied on.** This is the reason to do it.
2. **A better way between Foyer and Coles.** Smaller, and not enough by itself.

| Today, from the home screen | With an app |
| --- | --- |
| A timer rings only if the server can reach the phone | The phone holds the timer and rings without a connection |
| It's silent when the phone is | An alarm rings through silent and Focus, once the person allows it |
| A notification on an iPhone can only be opened | Buttons on it: "Done", "5 more minutes" |
| The countdown is seen with Foyer open | The countdown is on the lock screen |
| On an iPhone, nothing can be shared to Foyer | Share a product from Coles' app, and it opens Foyer's form for it |
| "Send to Coles" leaves for another browser | It opens in a browser inside the app |

**Not part of it:** rewriting Foyer's screens, reading a Coles trolley, orders or stock, holding anyone's Coles sign-in, or a list in the public stores. The home-screen app stays, and loses nothing.

## How

**An app in .NET MAUI, showing Foyer's own pages, with native code only for what a page can't do.**

| Considered | Why not |
| --- | --- |
| Xamarin | Its support ended in 2024. MAUI is what came after it |
| Every screen made again natively | Each change would be made two or three times |
| Blazor Hybrid, using Foyer's components in the app | They're drawn on the server with htmx, and would have to be changed to run on a phone |
| Capacitor | It would do. MAUI keeps to the language and tools Foyer has |

- The code goes in `apps/Foyer.Phone`, with a solution and a build of its own, so building Foyer never needs the phone tools.
- A page tells the app things through one small script (`js/app.js`): a timer started, changed or stopped. In a browser it does nothing.
- On an iPhone the countdown and the widget are a small extension in Swift. MAUI can carry one but not write it.

### Signing in

The phone's own browser does it, never a box inside the app. Foyer signs the person in as it does now, then gives the app a code, good once and for a minute, tied to a secret only that app holds. The app swaps it for the same kept session a browser has ([ADR-0020](../adr/0020-staying-signed-in.md)).

[ADR-0002](../adr/0002-every-part-has-a-whole-api.md) says an app is a public client of the provider. That gives tokens for the API, and the pages need a session. It would also need another registration in each home's provider, and Entra ID may name the same person differently to it. So this is a deviation, and needs an ADR before it's built.

A button on a notification acts while the app is closed. It uses a key for that phone which can do that one thing, to that person's own timers, and ends with their sign-in.

### Notifications

- **A timer is set on the phone when Foyer is told of it,** and the server still sends its own. Whichever comes second says nothing.
- **Stopped or changed on another phone,** the server tells this one. It may not hear while it's offline, so an alarm says what it was for and when it was set, and never that something *is* so.
- Android and iOS each have a sender behind `IPushTransport` ([ADR-0018](../adr/0018-one-service-for-notifications.md)): Google's (FCM) and Apple's (APNs). Kinds, choices, quiet hours and the bell stay as they are.
- **One phone, one way.** Signing in to the app turns off that phone's browser notifications.
- **Google and Apple mustn't read them.** Web Push is encrypted to the phone and these aren't, so Foyer encrypts the words itself and the app opens them.
- Only what somebody set a time for may ring as an alarm: cooking and kitchen timers first, then medicine times once Foyer has those. Each person turns it on for themselves, for each kind.

### Coles

- **Share to Foyer** opens the page `/mise/products/shared`, which Android's home-screen app has already. It fills in the form and saves nothing by itself.
- **"Send to Coles"** opens the same address as now, in the system's in-app browser. Whether Coles keeps somebody signed in there is Coles' and the phone's business. Foyer doesn't see it.

## To prove before building

Each could change the plan. They come first, as throwaway work.

1. **Foyer's pages on an old Android phone.** They need a recent WebView, which needs a recent enough Android. MAUI itself needs Android 7. *Anyone can look now: open Foyer in Chrome on that phone.*
2. **Foyer offline inside an iPhone app.** As far as we know, saved pages (a service worker) work there only for addresses fixed when the app is built. If so, an app built for one home has offline cooking, and one app for everybody's homes doesn't.
3. **The session swap** above, with a real provider, and that it lasts as long as it should.
4. **The baby camera** in the app's pages: picture, sound, full screen.
5. **An alarm that rings** with the phone locked, silent and offline, on both.
6. **Building for iPhone without a Mac at home,** on GitHub's. It's possible to build that way, but finding a fault on the phone is much harder.

## In this order

| Stage | What | It's finished when |
| --- | --- | --- |
| 0 | The six proofs | Each has an answer written here, and the ADR on signing in is agreed |
| 1 | **Android:** Foyer's pages, signing in, links, offline | A week's use with nothing worse than in the browser |
| 2 | **Android:** timers and alarms on the phone, buttons, notifications through Google | Timers ring on time locked, silent and offline, and never twice |
| 3 | **Android:** Share to Foyer, and Coles inside the app | A product goes from Coles' app to an ingredient |
| 4 | **iPhone:** stages 1 to 3 | The same, on an iPhone |
| 5 | **iPhone:** the countdown on the lock screen | It agrees with Foyer when a timer is changed elsewhere |
| 6 | Later, each on its own: widgets, the camera's sound in the background, the public stores | |

Android goes first because it costs nothing and needs no Mac. It proves signing in, offline and the alarms before any money is spent. **If iPhones are what the home uses, most of the benefit comes at stage 4,** so stages 2 and 3 are kept small.

It waits for Feeding to have moved over completely, so that there's one place for its reminders.

## What it needs

| | Android | iPhone |
| --- | --- | --- |
| Account | None to install from a computer | Apple Developer Program, US$99 a year |
| Computer | Any | A Mac, here or on GitHub |
| Phone | Android 7 for MAUI; Foyer's pages probably want newer | iOS 15 for MAUI; iOS 26 for alarms through silent |
| Getting it on a phone | A cable, or the file | TestFlight. Each build stops after 90 days |
| Sending | A Firebase project | A key from the developer account |

Google is bringing in checks on who made an app, for installs outside its store, from 2027 in most countries. Installing from a computer stays possible, and there's a free account for up to 50 phones.

It also has running costs in time: an app follows each year's iOS, Android and .NET, where a page only follows Foyer.

## One app for everybody's homes

Foyer is hosted by each home for itself, and that's hard for an app in the stores:

- Apple's sending key belongs to whoever publishes the app. Other homes would need a relay run by the publisher, or their own build.
- Links that open the app, and perhaps offline, work only for addresses fixed when it's built.
- The stores want a privacy policy and a home their reviewers can try. Apple may refuse an app that is only a website. Google wants a test first, with at least 12 people for 14 days, from new personal accounts.

So the first app is **built by a home for its own address**, with the address, name and keys as settings of the build. A public one is a decision for later, with its own plan.

## Testing

- What the app decides (which alarm stands, which of two tells) is plain .NET and has unit tests. The session swap and the senders are tested in Foyer's own suites. Never with Google's or Apple's real service.
- The Android app runs in an emulator in its own build. Alarms, silent, calls and a flat battery are tried by hand on a real phone, from a list kept beside the app.
- Foyer's suites keep running against the browser: that stays the main way in.

## Still to decide

1. Which Android version the old phone has, and whether Foyer works in Chrome on it.
2. Whether there's a Mac to use.
3. Whether the Apple account is worth US$99 a year for a home. Not needed until stage 4.
4. Which kinds may ring through silent.

## Sources

Read on 2 January 2027. Check them again before starting.

- [What .NET MAUI 11 supports](https://learn.microsoft.com/en-us/dotnet/maui/supported-platforms?view=net-maui-11.0), and [iPhone widgets with it](https://devblogs.microsoft.com/dotnet/how-to-build-ios-widgets-with-dotnet-maui/)
- [Apple's AlarmKit](https://developer.apple.com/documentation/alarmkit/scheduling-an-alarm-with-alarmkit.md): overrides silent and Focus; the person must allow it; a countdown needs an extension
- [Apple's membership](https://developer.apple.com/programs/whats-included/) and [TestFlight](https://developer.apple.com/help/app-store-connect/test-a-beta-version/testflight-overview)
- [Android's exact alarms](https://developer.android.com/training/scheduling/alarms): from Android 14 the person usually has to allow them
- [Android's checks on developers](https://support.google.com/android-developer-console/answer/16561738), and [Google Play's testing rule](https://support.google.com/googleplay/android-developer/answer/14151465), which was read only as a summary

Not looked up, and from general knowledge: service workers in an iPhone app, Apple's rule on apps that are only a website, who can read notifications on the way, and building on GitHub's Macs.
