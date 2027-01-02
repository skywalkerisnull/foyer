# Foyer's own accounts: the plan

**Planned, not started.** 2 January 2027. The decision, and why, is [ADR-0029](../adr/0029-foyers-own-accounts.md). This is how it works, and in what order it's built.
*(Inferred)* marks what I concluded rather than read or tried. Times and limits here are proposals: those that aren't a protection become settings for whoever runs Foyer (ADR-0019).

- [Words](#words)
- [What people see](#what-people-see)
- [Signing in, inside](#signing-in-inside)
- [Ways in](#ways-in)
- [People, homes and children](#people-homes-and-children)
- [Sessions, and asking again](#sessions-and-asking-again)
- [Recovery](#recovery)
- [Open sign-up](#open-sign-up)
- [Addresses](#addresses)
- [A home on Entra ID](#a-home-on-entra-id)
- [Assistants, the phone app and API clients](#assistants-the-phone-app-and-api-clients)
- [Keys](#keys)
- [Mail](#mail)
- [Threats](#threats)
- [What's tested from outside](#whats-tested-from-outside)
- [In this order](#in-this-order)
- [Sources](#sources)

## Words

- **Alone:** one home runs Foyer for itself.
- **Shared:** one Foyer with many homes, all at one address ([ADR-0014](../adr/0014-people-guests-and-households.md), stage 3, and [ADR-0028](../adr/0028-homes-kept-apart.md)). [Its plan](homes-apart.md) has the steps named here.
- **A method:** one way to show who you are. A passkey is a whole one. So is a password with an authenticator app. Neither half of that is.
- **Fresh:** they showed who they are in the last ten minutes, with a method of Foyer's own.

## What people see

**The first person, alone.** Foyer starts with no accounts and shows one page: "Type the code from your server".

```bash
docker compose exec foyer foyer first-code
```

It prints a code good for 30 minutes, and keeps its hash. They type it, give a name, make a passkey and write down their username and ten recovery codes. They're an adult of the home, and the one who runs Foyer. The code isn't printed in the log: logs are often sent elsewhere.
Once anyone has an account the page is gone, and the command refuses. **That nobody has one is checked again when the code is used**, in the same transaction that makes the account: two codes, or an account made meanwhile, could otherwise make a second first person.

**The next person.** An adult presses "Invite", chooses whose place it is and adult, child or guest, and gets a link and a QR code to send however they like. It's good once, for seven days. **It says which home it's for, and for whom when that's known,** before anything is shown. "Who are you?" is asked only then, lists that home's people only, and not at all when it was made for one person (ADR-0028). Without an invitation nobody sees a name where there are many homes. Whoever opens it makes an account or signs in to theirs.
The adult then sees who took it and says "Yes, that's Sam", which is ADR-0014's question, already there. Until they do, Sam has only what anyone new has.

**Signing in.** One button, "Sign in with this phone", with no name to type. Under it, "Another way": a password, Google and so on, a recovery code. On a device Foyer hasn't seen there's also "I have a code", for a child's (see "Children").

**Shared, the first page is never the server's code.** That page isn't there at all, with accounts or without. A visitor sees the sign-in page, and "Make an account" under it once sign-up is open (built in step 14, opened after 15). Until then it says "Foyer is by invitation just now", and an invitation's own link is the only way to a new account.
Whoever runs it gets the first account by a link that `foyer first-code` prints there, so no stranger finds a page waiting to be claimed.

**Making an account there:** a name, an email and its code, a passkey, the recovery codes. Then "Start a home" or "I have an invitation". An account with no home can do nothing else.

**Your account** (`/account`) has the methods, the recovery codes (how many are left, never which), where you're signed in, what has happened lately, a copy of what the account holds, and "Close my account".

## Signing in, inside

1. A page needs somebody. As today, `AddOpenIdConnect` sends them to the provider, which is now Foyer's own `/connect/authorize`.
2. If that browser has an account session, they go straight back. Otherwise they're shown the sign-in page. Identity checks the method.
3. OpenIddict gives a code. Foyer swaps it for an ID token, an access token of ten minutes and a refresh token, and `KeptSignIns` keeps the session exactly as now.
4. The pages call the API with the access token, and `AddJwtBearer` checks it against Foyer's published keys.

- **A container needn't reach its own public address.** Many home routers can't send a request back in. So Foyer's calls to its own provider go to the front directly (`Self:FrontUrl`), while the address in them stays the public one. The spike did this in one process. Across containers it still has to be tried.
- **The token says** the subject, the name, the session (`sid`), when and how they last showed who they are (`auth_time`, `amr`), and the home it's for, as `home`. It never says adult, child or guest: the membership does, at each request. A token is for one home and opens nothing of another's (IDN-033).
- **`preferred_username` isn't put in Foyer's tokens**, as `ServersOwn.Names` would believe it.
- **Settings:** `Auth:Own` turns it on. With `Auth:Authority` set as well, people go on signing in there, and who runs Foyer is offered the change-over (below). With neither, Foyer doesn't start, as today. **Not for a real home before step 8 is in:** until then nobody is told when an account is recovered.

## The pages

Drawn first, and shown to the owner on 2 January 2027. **Decided:**

1. **The button says "Sign in with this phone"**, and under it "The way you unlock it: your face, finger or PIN". On a tablet or a computer it names that instead. "Passkey" is said where one is made, as that's the phone's own word for it, and never has to be known to sign in.
2. **"Hello, Alex" on a device used before**, by the same cookie that marks a device as the account's own (see "Waits after wrong tries"). "I'm not Alex" forgets it. So a signed-out device shows a first name to whoever holds it, and nothing else of theirs.
3. **One recovery code is typed back** before the set-up ends. Foyer names which, and it isn't used up by that.

One page does one thing. Each has one main button, the last thing on the page but for the quiet links under it. Below, main buttons are in **bold** and links follow in their order. Names are examples. "Credential", "federation" and "factor" are never said. The look is Foyer's own (`foyer.css`), and Lumen's violet isn't used.

**Signing in**

| Page | Says | Buttons and links |
|---|---|---|
| A device used before | Hello, Alex | **Sign in with this phone** (The way you unlock it: your face, finger or PIN) · Another way · I'm not Alex |
| A new phone or tablet | Sign in to Foyer. Foyer hasn't been used on this phone yet. | **Sign in** (Your phone finds your passkey, if it has one) · I have a code · Another way |
| A new computer | Sign in to Foyer. Foyer hasn't been used on this computer yet. Have your phone with you. | **Sign in with my phone** (You'll get a square code to point its camera at) · I have a code · Another way |
| Another way | Another way to sign in | My other phone or tablet (One that already opens Foyer) · A password (And the six numbers from your app) · Google · A recovery code (From the paper you kept) · None of these work |
| A password | Sign in with your password. Next you'll need your numbers app. *Username, Password* | **Next** · Another way |
| Its second half | Type the six numbers. Find Foyer in your numbers app. *The numbers it shows now* (If they change while you type, use the new ones.) | **Sign in** · Another way |
| Too many wrong tries | Wait one minute, then try again. That's five wrong tries. Each wrong one now makes the wait longer, in case it isn't you. This phone still works, with no wait. | **Sign in with this phone** · I can't get in |

The last sentence and button of "Too many wrong tries" are only there on a device that has signed in before.

**The first person**

| Page | Says | Buttons and links |
|---|---|---|
| The server's code | Welcome to your new Foyer. First, show that this is your server. Type this there: `docker compose exec foyer foyer first-code` *The code it shows* (It's good for 30 minutes.) | **Next** |
| Step 1 of 3 | What should Foyer call you? Everyone at home sees this. *Your first name* | **Next** |
| Step 2 of 3 | Now make your way in. You'll open Foyer the same way you unlock this phone: your face, finger or PIN. There's no password to remember, and nothing for anyone to steal. Your phone calls it a passkey. | **Make my passkey** · Use a password instead |
| Step 3 of 3 | Ten codes to keep on paper. If you lose your phone, one of these lets you in. Each works once. Write this down too. Your username: alex. *The ten, numbered* | **Print them** · I've written them down |
| Still step 3 | Type number 4 from your paper. So we both know it can be read when you need it. *Code number 4* (This doesn't use it up.) | **That's it** · Show them once more |

Near the codes it also says where to keep them, and what's lost without them: "With your passport is a good place. Not on your phone: you'd lose both at once." The step isn't over until one has been typed back.

**A password with an app**

| Page | Says | Buttons and links |
|---|---|---|
| The password | Choose a password. Four or five words you'll remember work well. *Your username, Your password* (12 letters or more. Spaces are fine.) | **Next** · Use this phone instead |
| The app | Add Foyer to your numbers app. An app on your phone that shows six new numbers every half minute. You may have one for your bank or work. | **Open my numbers app** · It's on another phone · I don't have one |
| On another phone | Point your numbers app at this. In the app, press + or Add, then hold that phone's camera over the square. *The square* | **It says Foyer now** · It can't see the square |
| The numbers | Type the six numbers. Find Foyer in your numbers app. *The numbers it shows now* | **Save my password** |

**After Google**

| Page | Says | Buttons and links |
|---|---|---|
| Not known | New here, or do you have an account? Google says you're sam@home.example. Foyer hasn't seen that sign-in before. | I have an account (Sign in once more, and then Google works too) · I'm new here (Make an account) · Stop, and go back |
| Signed in again | *Sam, sam@home.example.* Use Google to sign in from now on? Your other ways in stay as they are. | **Yes, add Google** · No, leave it |

**Somebody new, and a child**

| Page | Says | Buttons and links |
|---|---|---|
| Who | Who's the invitation for? *Those here with no way in yet, or Somebody new and their first name* | **Next** |
| As what | What is Rose here? *An adult* (Can change things and invite others), *A guest* (Sees only what you choose to show), *A child* (You make their account with them) | **Make the invitation** |
| Sending it | Send this to Rose. It works once, and for seven days. *The square* Beside you? Rose can point a phone's camera at it. | **Send it** · Cancel this invitation |
| What Rose sees | Alex has invited you, Rose. To the Maple house, as a guest. There you share things like meals, dates and lists. | **Come in** · I have an account already · I'm not Rose |
| After that | Is that Rose? Somebody used your invitation just now, on an iPhone. Check with Rose that it was her. Until you answer, they see what any newcomer does. | **Yes, that's Rose** · No, shut them out |
| A child's account | An account for your child. You look after it until they're older. They need no email and no password. *Their first name, A username* (For signing in. Foyer made it from the name.)*, Year they were born* (You can leave this out.) | **Next** |
| Its code | Now pick up Robin's tablet. Open foyer.home.example on it, press I have a code, and type this: *The code.* Good once, for 15 minutes. Lost the tablet one day? Come back here: you end the old one and get a new code. | **Robin is in** |
| On the tablet | Type the code. It's on your grown-up's phone. *The code* | **Next**, then the passkey |

**Your account**

| Page | Says | Buttons and links |
|---|---|---|
| `/account` | Your account. *Your ways in:* each with when it was last used, and Recovery codes (9 of 10 left) | Change · New ones · Add another way · Where you're signed in · What has happened · A copy of what Foyer keeps · Close my account |
| Where you're signed in | Where you're signed in. Don't know one of these? End it. *Each device and assistant, and "You're using this one"* | End, on each · Sign out everywhere else |
| Ending one | Sign out the Android tablet? Foyer closes there in a second or two. Whoever has it can't open it again without your passkey or a code. If it was lost or stolen, also remove its passkey if it has one of its own. | **Yes, sign it out** · Leave it |
| Which home?, in several only | Which home? You can change it at any time, from your picture at the top. *Each home they're in, by name, with what they are there* | The home itself |
| The account menu | *Alex*, and under it *The Maple house* when they're in several | Switch home, when they're in several, then what the menu has now |
| Switching, in several only | Switch to another home. Only here. Your other devices stay where they are. *The others, and "You're here"* | The home itself · Stay in the Maple house |
| Asking again | Is it still you, Alex? You're about to connect a bank, so Foyer checks first. After this it won't ask again for ten minutes. | **Yes, it's me** (Use your face, finger or PIN) · Another way · Go back without connecting |

**Locked out**

| Page | Says | Buttons and links |
|---|---|---|
| I can't get in | Let's get you back in. Which of these do you have? | My paper with the ten codes (You're in straight away) · Another adult at home (They can let you in again) · The server Foyer runs on (For whoever looks after it) · I have none of these |
| A recovery code | Type one of your codes. Any one you haven't crossed out. *Your username, Recovery code* | **Let me in** · I don't have my paper |
| In again | You're in. Cross that code out. Everywhere else has been signed out, and your old password doesn't work meanwhile. First, make a new way in on this phone. Then you'll get ten new codes. Keep the old paper until you've pressed Done on the last page. Until then nothing counts, and after half an hour it's all as it was. Your money pages stay shut for three days, in case this wasn't you. *(The three days aren't built yet, so the page doesn't say that until step 8.)* | **Make my passkey** |
| Another adult | Ask somebody at home. Another adult opens Foyer, goes to People, and sends you a new invitation. You'll have a new account in your old place. What only you could see doesn't come along, such as your own calendars and your money pages. | **I have my invitation** · Go back |
| None of these | Then this account can't be opened. Nobody can open it for you: not us, and not anybody who rings and says they can. If you find your paper or your old phone one day, it will work again. You can still come home. An adult there can invite you again. Living alone? Whoever looks after the server can let you in. | **Go back** |

A way that isn't there isn't offered: no "Google" before step 10, and "You're in straight away" is for a home that runs alone.

## Ways in

| Way | Rules |
|---|---|
| Passkey | Kept on the device or in its password manager, and always with a fingerprint, face or PIN (`UserVerification` required). Ten for an account. Which make isn't checked |
| Password and authenticator app | Never one without the other: a password is only saved once the app's first code is right. At least 12 characters, up to 128, no rules about kinds of character, never made to change on a date. Refused if it's in a known breach. Each code works once |
| Google, Apple, Microsoft | Good for signing in. Not fresh: nothing in them says reliably how somebody signed in there, so sensitive things ask for a method of Foyer's own |
| A provider of one's own | Alone: any OpenID Connect provider, set up on Running Foyer. Shared: only those whoever runs it has set up |
| Recovery code | Ten, each used once, 80 random bits, kept with the password hasher. Making new ones ends the old |

**Username or email.** A passkey needs neither. A password needs a name to go with it: alone, a username; shared, the confirmed email, and for a child a username within their home. **A recovery code needs that name too**, as the codes are kept with a slow hash and Foyer has to know whose to try.
So alone, **everyone has a username**, whichever way they sign in: Foyer makes one from their name, and they may change it. It's shown and printed on the same paper as the recovery codes, and is on `/account`. Shared, the email is on that paper instead.

**Finding usernames by trying them.** A username is easy to guess and isn't a secret: nothing is safe only because nobody knows it. Still, Foyer doesn't say which exist:

- A wrong name and a wrong password, or a wrong code, get the same words, after the same work: a name nobody has is checked against a made-up hash, as many times as a real one. The waits below come for it just the same.
- No page asks "does this name exist?". Signing in with a passkey and "I have a code" take no name.
- "That name's taken" is only said to somebody already let in: with the server's code or an invitation, or signed in. Foyer offers a free one first, so it's seldom said.
- One address trying many names is stopped by its own limit, whichever names they are.

**Breached passwords** are looked up in Pwned Passwords. Only the first five characters of a hash are sent, with padding, and the service asks for no licence or credit. If it can't be reached, a short list of the commonest that's shipped with Foyer is used, and the real one is asked at the next sign-in. A home that wants nothing sent
can turn it off and have that list alone.

**Joining a Google sign-in to an account**

1. Somebody comes back from Google, and the issuer and lasting id aren't known. Nothing is made. What came is kept for ten minutes in that browser, encrypted.
2. "New here, or do you have an account?" It's the same page whether or not that email has an account, as saying so would tell a stranger.
3. "I have one": they sign in with a method they have already, and see "Add Google (s…@home.example) to your account?" Only then is it added.
4. "I'm new": an account is made. Shared, its email counts as confirmed only after Foyer's own code, whatever the provider says.

For Microsoft the lasting id is the tenant and `oid` together, and the issuer is checked against the tenant. For Google and Apple it's `sub`. The email is only for showing. An account whose address isn't confirmed can't be joined to anything, or somebody could make one in another's name and wait.

Google, Microsoft and Apple go through OpenIddict's client, which knows each one's habits, rather than four handlers of ours. Apple needs a secret that's made afresh before six months are over, and gives the name only the first time *(from memory: Apple's page couldn't be read)*. Foyer already signs such things for Entra ID.

## People, homes and children

```text
 account ── sign_ins ── person ── membership (adult, child, guest) ── home
```

- **One account, one person in each home.** `home.sign_ins` joins them: issuer is Foyer's own, subject is the account's. Held against its three unique indexes:

  | Unique today | With accounts |
  |---|---|
  | `person_id`: one sign-in a person | Stays right. Passkeys, Google and the rest are the account's methods and never rows here. In two homes somebody is two rows in `people` (ADR-0028), each with a sign-in of its own |
  | (`issuer`, `subject`) | Stays while there's one home. With several, the same account is in each, so the home goes in front, as ADR-0028 says |
  | (`issuer`, `object_id`), where there is one | Foyer's own accounts leave `object_id` empty, so it says nothing of them. The home goes in front of it all the same |
- **Two homes, two memberships.** What they may open, their settings and their devices' notices go by the membership.
- **Leaving a home** ends the membership and that home's sessions and tokens at once. Their records keep their name, as ADR-0014 says. The last adult can't leave: they close the home or make another adult first.
- **Closing an account:** fresh; refused while they're the only adult of a home with others in it; held for 14 days, when signing in brings it back; then every row in `accounts` goes, but for an entry without a name that it was closed. The homes are told, and keep what was the home's.
- **Merging two people** (`people-4-merging`) already refuses when both sign in. Two accounts are never merged: one is left.

### Children

- **An adult makes the account** and the home manages it. It holds a name, a username, perhaps a birth year. No email is asked for.
- **Their device gets a passkey from a code the adult shows**, good once for 15 minutes. That's also how it's put right when a tablet is lost: the adult ends the old device and shows another code. On the child's device it's "I have a code" on the sign-in page, then the code, then the passkey. It's eight letters and figures, half the length of the others, as a child types it and it's good for so short a time. A wrong code, a used one and an old one get the same answer, and wrong ones are made to wait by address, as below. The adult never knows a password, and no child needs an authenticator app.
- **Shared devices aren't designed for.** Each has its own.
- **Adults of the managing home** can end its sessions, put it right and close it. They can't sign in as the child, though one holding the device could. The child sees what was done.
- **In a second home,** such as another parent's, that home's adults decide only about their own membership. **When the first home puts the account right, the second asks its own adults again before the child's place there opens**, or one parent's home would be a way into the other's.
- **Growing up:** an adult hands it over. The young person makes their own methods and codes, and from then on nobody else can put it right.
- **Nobody under age signs up alone.** Shared, making an account says it's for adults. What the law asks of a service that children use differs by country, and somebody who knows has to say, before it opens.

## Sessions, and asking again

| | Alone and shared |
|---|---|
| How long | As ADR-0020: 30 days after it was last used, 180 at most |
| Between | The access token lasts ten minutes, and renewing asks whether the account and the session still stand |
| Ended | The containers already ask the database each second who may open what (`PartsStore`); after a quiet minute, before the next request is answered ([ADR-0030](../adr/0030-what-is-due-and-what-a-phone-does.md)). They ask which sessions ended too, so it counts in a second or two and not in ten minutes |
| The list | Kind of device, browser, since when, last used, which home. A rough place only if it can be known without asking another company. Assistants and apps are in it |
| Everywhere | "Sign out everywhere" ends every session and token, this one too if they like, and assistants unless they untick that |
| By itself | A changed password, a removed method or a recovery ends every other session |

### The home in a session

**The home is signed, in the session and in every token that goes outside.** A browser's session has it in its closed cookie, and Foyer's own pages carry it on their calls from there (`OwnCall`), so the tokens of Foyer's own front (`foyer-web`) don't say it again: two places could say two homes after a switch. Every other client's tokens have a claim, `home`, in access, identity and refresh alike, and a renewal copies it from the refresh token. A session is for one home, and so is a token. What somebody is there, an adult, a child or a guest, is never in either. Nothing else says which home it is: not the address, a header, a form or a parameter.

- **In one home**, it's put in as they sign in, and nobody is asked anything. So it is for a home that runs alone. **There's no trace there of there being others**, as the owner confirmed on 2 January 2027: no "Which home?", no "Switch home", and no home's name under theirs in the menu. Only homes they can open now count: not one whose membership is over, nor an invitation they haven't accepted.
- **In several, they go to the home they used last on that device.** What the device remembers is a hint and decides nothing: their place there is looked up. **"Which home?"** is asked only when it remembers none, or one they've left. It lists the homes they have a place in, by name.
- **Until they've answered, the session has no home.** What that may open is a short list, kept in one place: "Which home?", `/account` and signing out. `HomeGate` reads it from there, and refuses everything else.
- **Switching** is in the account menu, and is a form like any other. In one transaction Foyer checks their place there, makes a new session and ends the old one on the server. The browser gets a new cookie. It's for that browser only: their phone stays in the home it was in.
- **A late answer never brings the old session back.** It has ended on the server, so its cookie is refused even if it returns. And no answer to a request that came with a session that has ended or been replaced since may set a cookie at all. That's looked at as the answer begins, not as the request came in. The test: a slow request begun before the switch, with its renewal due, is answered after it, and the browser is still in the new home.
- **Access tokens given under the session that ended stop too**, in the second or two it takes every container to hear of it, and not when their ten minutes are over. Its refresh token is ended in the same transaction.
- **Switching proves nothing.** When and how they last showed who they are goes along as it was, so what asks "Is it still you?" goes on asking by the same clock.
- **A page that was open from before** says which home it's for. What it sends after a switch is refused, and never done in the other home. What a phone keeps to use without a connection is kept apart by person and by home.
- **Put out of the home a session is for**, they're nobody there at once. At their next page they go to "Which home?", or straight to the only one left, or are told they've none.
- **Assistants, the phone app and API tokens have sessions of their own**, each for one home. A switch in a browser doesn't touch them.

Signing out ends this browser's session, whichever home it's for.

**What asks again.** When it isn't fresh, Foyer sends them to the provider with `prompt=login`, and comes back to what they were doing. A form that's posted is kept and shown again to press: it's never sent by itself.

| Fresh within ten minutes | Fresh within twelve hours |
|---|---|
| Adding or removing a method, new recovery codes, changing the email | Opening Prospera |
| Connecting a bank, renewing its agreement, connecting a mailbox or calendar | Running Foyer's pages |
| Letting somebody into a part that's only for those let in | |
| Inviting an adult, making somebody an adult, putting a child's account right | |
| Letting an assistant in, or letting it change more; making an API token | |
| Taking a copy of a home or of Prospera; closing an account or a home | |

It's one policy, `Policies.Fresh`, named on the method as well as on the page. A test lists the methods that need it. An assistant can do none of the ten-minute ones, and runs nothing of Foyer. Prospera it may read if an adult let it: see "How 6 came out".

For a home on Entra ID it's off, with no switch until somebody can try it. Asking Microsoft again should work the same way, with `prompt=login` and `auth_time` *(from memory)*, and a passkey in Foyer is the better answer there.

## Recovery

This is where accounts are stolen: whoever can't break the front door says they've lost the key. So each way needs something the thief wouldn't have, or time in which the owner hears of it.

**First, don't need it.** Setting up asks for a second method or for the recovery codes to be written down, and a passkey that lives on one device only is pointed out. Home says so again when one method is left, or two codes.

| What they still have | Shared | Alone, without mail |
|---|---|---|
| Another method | Sign in, and remove the lost one | The same |
| A recovery code and their email | Both: in at once | – |
| A recovery code only | In after three days | In at once |
| Their email only | In after seven days | – |
| Neither, with another adult at home | A new account takes their place in the home | The same |
| Neither, and alone in the home | **Nothing can be done** | `docker compose exec foyer foyer let-in <name>` on the server |

What holds for all of them:

- **Everything else of theirs is told at once**: each signed-in device, the bell, mail where there is any. "This wasn't me" is one press, needs no sign-in on a signed-in device, and stops a recovery that's waiting. What it does once one is finished is under "Before any real home uses accounts".
- **When it's done**, every other session and token ends, the old password goes, new recovery codes are made, and they make a passkey before anything else.
- **For three days afterwards** nothing in the ten-minute column above works, and Prospera stays shut. An old method they still have lifts that. Nothing else does.
- **Trying is limited** for the account and the address, and every answer is the same, account or not.
- **It's in the account's history for good.**

**By email only.** They ask, and give a code from the mail. A wait of seven days begins, with a mail at the start, after three days and on the last. Then a new link, and a passkey. Anyone in their homes sees "Sam is getting back in", and **each home that has another confirmed adult asks that adult "Is this Sam?" before Sam's place opens**.
So a stolen mailbox by itself gets nobody into a home with two adults. In a home with one, the seven days and the warnings are all there is. Somebody may turn recovery by email off for themselves, when they have two other methods.

### A code from paper, and who else has what

Somebody else may have the phone, or the paper. So a code begins a recovery that **has to be finished within 30 minutes**, by "Done" on "Is anything lost?":

- **Nothing of it counts before "Done".** What's ticked there to be removed goes then, and the old paper, the old password and the other sessions with it, all in one transaction. The pages say so: keep the old paper until then.
- **While it lasts** only the browser the code was typed in goes on with it. Everything else gets a page that says somebody is getting back in and how long that may take: an old passkey or password, however right, and the new passkey too, as it may have reached the lost phone by an Apple or Google account they share. Whoever loses that browser types another code from the old paper. It goes on with the same 30 minutes, and what was made before it is gone. A browser that was signed in keeps its session, and is only kept out for that time.
- **Finished,** the old paper and the old password are gone for good. The page says to take a lost phone off the Apple or Google account first: a new passkey that reaches the phone opens the account from then on.
- **Not finished in time,** it never was: the account is exactly as it was, but for the codes that were used. Each browser is signed in as it was before, also the one the code was typed in. An invitation that another adult made for them is there until "Done" too. `/account` says that somebody used one.
- **Then no code begins another for 30 minutes more**, so whoever has the other ways in always has that long to sign in and get new codes, and the paper is worth nothing. Having to wait doesn't use a code up.

| | What they can do to the owner | What the owner does |
|---|---|---|
| **Somebody has the phone, and can unlock it** | Before a recovery, whatever the owner could do in the account: take away the owner's other ways in, so that only the paper is left, or make new codes, and then the paper is worth nothing for good. During a recovery, nothing. After it, they're in again if the phone is still on the owner's Apple or Google account and the new passkey reaches it, or if the owner didn't finish | Takes the phone off that account at Apple or Google. Types a code, makes a new way in and new codes, ticks the phone, "Done". Left unfinished, another code begins again an hour after the first. If the paper is worth nothing: another adult, or the server's command (step 8) |
| **Somebody has the paper, with the username on it** | Keeps the owner out for 30 minutes at a time, with at least 30 between, as often as there are codes left. **Or finishes, takes the owner's passkeys off, and has the account** | Signs in as always when the time is over, reads what happened and gets new codes. That ends it. If the thief has finished, and the owner's ways in are gone: another adult, or the server's command (step 8) |
| **One has the phone and the other the paper** | The paper is the stronger. The phone can't stop a recovery, only outlast one that isn't finished | As above |

That the paper alone is enough is the plan's choice for a home of its own ("In at once"), and the page with the codes says so. **A notice will usually come too late to stop a recovery**: it takes a thief a few minutes. What it does is have the owner hear of it, and stop the account. So step 8 needs a way back as well, below.

### Before any real home uses accounts

All of these are part of step 8, and none is done yet:

1. **The notices.** As a code is used, and as a recovery is finished: to every device of the person's, every other adult, and mail where there is any. **They go to the devices and the address as they were before the recovery.** Whoever finished it can't take those off first.
2. **`foyer let-in` at the server** (below), for whoever has nothing left. Getting in again by it ends the ways in that were removed for good, also as a button to stop the account with.
3. **A way back after a recovery that wasn't the owner's.** "This wasn't me" can be pressed from the notice, and from a way in that the recovery removed. **It never hands the account over**, as the lost phone is exactly what a thief may have. It stops the account on every device and tells the other adults, and that's all. Getting in again is then by another adult or by `foyer let-in`, and by nothing else: not by a code, and not by a way in from before or after. So whoever presses it wrongly, or from a stolen phone, costs the owner time and never the account. A way in that was removed is kept for this alone, for 30 days or until they're in again by `foyer let-in`.
4. **The three days after a recovery.** Prospera stays shut, and no way in can be added, changed or removed. So whoever finished one that wasn't theirs can't settle in before the owner has heard of it.
5. **A try on a real iPhone and a real Android phone,** with a lost phone that's on the same Apple or Google account as the new one.

**Not yet looked at by somebody else.** The second review's last look didn't take place. Until somebody has looked again, no real home uses accounts. It's these: the strict pages' files and the service worker; the old cookie names; the sign-in pages' own allowance; and live pages being cut off when their session ends.

**Another adult.** ADR-0014 has this already, as moving a sign-in. The place, and the home's records of them, go to the new account. Connections, calendars, private choices and assistants don't, and every part that's only for those let in is shut to it. The old account stays as it was, and may still be recovered, unless it was stopped: a stopped account is never recovered. This is for a real loss, and the old account is told. So that one adult can't quietly take another's place:

- **Everybody is told at once:** every other adult, and the person by every way we have. Until those notices exist (step 8) it's offered nowhere.
- **The new account waits a day** before it's good, unless another adult confirms it sooner. Whoever made the invitation can't be the one who confirms.
- **What was only theirs is set aside for 30 days**, and never deleted by this.
- **The invitation ends** when it isn't needed: the person signs in, their sign-in changes, or it's cancelled where it was made.

**A child's** is put right by an adult, as above.

**On the server.** `foyer let-in <name>` prints a link good once, for 15 minutes. It names the account it's for, writes down that the server was used, tells every device, and starts the three days. The same command with `--ends-sessions` is for a stolen phone when nobody can sign in. It works with Foyer unable to send anything.

### What support may do

Only in a shared Foyer. Alone, there's nobody but whoever runs it.

| May | Never, and there's no way to in the program |
|---|---|
| See whether an account is held, closing or recovering, and since when | See anything in a home, or sign in as anyone |
| Send again what was sent, to the address that was confirmed | Change an address, or send to another |
| End an account's sessions. Hold an account. Stop a recovery | Add or remove a method, give a code, shorten or skip a wait |
| Say what the ways back are | Say whether an address has an account, or which home somebody is in |

Staff sign in with passkeys, at an address of their own, with accounts that are in no home. Each act names who did it and why, the person sees it in their history, and lifting a hold that support put on takes the person's own method.
Somebody pleading, in a hurry, or with convincing papers is who these rules are for.

**Whoever runs the database can do anything, in any design.** That's said to people before they begin (ADR-0014), and in a shared Foyer such access has two people and a record.

## Open sign-up

`Auth:SignUp` is `invited` or `open`. It's `invited` unless said, and `open` is refused until the last step below.

- **Never saying who has an account.** Signing up with a known email looks the same and sends that person "You have an account already". Signing in with a wrong name or a wrong password takes as long and says the same. Mails go from a queue, so that their time shows nothing. Signing in by passkey never takes a name, so there's nothing to ask it about.
- **Nothing is made until the email is confirmed**, in the browser that asked. What isn't within a day is removed. The address is how somebody reaches the account, never proof of who they are.
- **Limits**, counted in the database so that all containers count together: by address (a whole IPv6 /64 as one), by account, by email's domain, and for all of Foyer. Today's `RequestLimits` stays in front.

| | To begin with |
|---|---|
| Accounts made from one address | 5 an hour |
| Codes sent to one mailbox | 3 an hour, 10 a day |
| Wrong passwords, app codes and recovery codes | Waits, see below |
| Different names tried from one address | 20 an hour |
| Homes begun by an account | 1 a day, 3 in all |
| Invitations waiting for a home | 20 |

**Waits after wrong tries** (also alone, from step 4). Five are free. The fifth wrong one brings a wait of 1 minute, the next 5, then 15, then an hour each time. The page says how long. Signing in starts the count again, and so does a day without a wrong one.

- **Counted for the name and the address together.** A stranger elsewhere makes only themselves wait, and one person at home doesn't hold up the others, who share an address.
- **A device the account has signed in on has its own count**, and no other holds it. It's known by a random word in a cookie, kept only as a hash and only for that account. Ending the device ends that too.
- **Many addresses at once:** after 100 wrong passwords in a day for one account, from anywhere, a password is taken only on the account's own devices until the day is over. A stranger could bring that about, so it never touches a passkey, a recovery code or a known device, and the person is told.
- **Recovery codes have no such total**, because a stranger could use it up and shut somebody out. They don't need it: 80 random bits aren't found by trying.
- **Passkeys never wait.**
- The waits are in the database, so all containers count together. They're looked at when somebody tries, and nothing runs by the clock.

**And:**

- **Bots.** In order: the limits, the confirmed mail, a field no person sees, and a small sum that the browser has to work out before a mail is sent. A puzzle from another company would send it every visitor, and the content security policy allows none. If it isn't enough, `open` goes back to `invited` at the press of a button, which changes nothing for those who have accounts.
- **Invitations can't be used to send mail to strangers.** Foyer gives a link, and the person sends it. If Foyer ever sends them, the home's name in it is cut short and can't hold a link.
- **Usernames and homes' addresses** that look like Foyer's own (`admin`, `support`, `accounts`) are refused.

## Addresses

A passkey belongs to a domain name, the relying party's id. A page may use it if its address is that name or one under it. It can't be an IP address, nor a name under which anyone can register, and apart from `localhost` the page must be `https`.

**Shared: one address for everything**, decided by the owner on 2 January 2027. Homes have no addresses of their own, and neither have the accounts. The id is that address's name, set by name (`ServerDomain`) and never taken from the request, and only that exact origin is accepted: Identity by itself also takes those under it.

- **One passkey opens every home** a person is in, and signing in goes nowhere else and back.
- **Foyer is one client of its own provider**, with one return address. There's no list of clients to keep in step with the homes.
- **The address may never change**, or everyone's passkeys stop. It should be a name that will be kept whatever Foyer is called.
- Nothing else is ever served at it or under it: no site about Foyer, no help pages, nothing of anybody else's.

**What's lost by it.** With the accounts at an address of their own, a browser itself would have kept every other page away from signing in. Now a fault that lets somebody's script into any page, of any part, is on the same origin as signing in and `/account`. Such a script can't read the cookies or copy a passkey. But while the page is open it can do what the person can, and put up a
"Sign in" that the browser takes for real. And nothing in a browser keeps one home's pages from another's: only the server does, by the `home` in the session and by row-level security (ADR-0028).

**What makes up for it**, each with a test:

- **A strict content security policy on signing in and `/account`:** only the scripts those pages need, by name and none written into the page; no part's scripts or styles, no Lumen, no pictures from elsewhere; forms only to Foyer; never in a frame. They're loaded as whole pages, never swapped into another, or they'd run under that one's policy.
- **They open only as pages.** A script elsewhere in Foyer is on the same origin, so it could read one, post its forms or open it in a window it holds. The browser says what it's asking for (`Sec-Fetch-Dest`, `-Mode`, `-Site`): only somebody going to the page gets it, only a form on Foyer sent as a page is taken, and a form there carries a word no ordinary page has. `Cross-Origin-Opener-Policy` lets go of whoever opened it, and no other page of Foyer may ask for a passkey (`Permissions-Policy`). A browser that says nothing of what it's asking for is told it's too old: every one with passkeys does.
- **No file that somebody uploaded is ever shown as a page from that origin.** A picture of the few kinds Foyer knows may be shown. Everything else is a download (`Content-Disposition: attachment`, `nosniff`), with a policy that allows nothing should a browser open it all the same (`GivenFile.Policy`, there now). That's also so for what comes from a mailbox, a feed or a shop.
- **"Is it still you?"** for what's sensitive, in the table above. What they're shown and agree to is for that act. A script can begin one, but not put a finger on the phone.
- **The same policy as now on every other page**, which allows no script written into it.

**What such a script can change before one of these pages opens,** and what stops it:

| It could | So |
|---|---|
| Change what the service worker keeps, which answers for files | These pages and all their files (`/_foyer/strict/`, the same files at a path of their own) are left alone by the worker, and the script and sheets say what's in them (`integrity`). A test finds the files from the pages |
| Have another worker for `/account` | A worker has to be a script from Foyer's own address. The browser says when it asks for one (`Service-Worker`), and only `/sw.js` is given. So nothing anybody uploads, and no other file, can be one |
| Have Foyer's own worker for `/account` alone | It's the same worker, and leaves these pages alone |
| Plant a cookie | A session's can't be read or written over by a script. One that isn't there can be planted, by pushing out the others: somebody is then signed in as the attacker. **Stays.** `/account` says whose it is |
| Change what's kept in the browser (`localStorage` and the like) | These pages read none of it |
| Draw a page that looks like these, at the same address in the bar | **Stays.** A passkey asked for there is good for nothing, as the question comes only from these pages. A password or a code typed there is the script's. It's one more reason for passkeys |
| Hold on to a window it opened | `Cross-Origin-Opener-Policy: same-origin` cuts the two apart |
| Be a bookmark that somebody presses on one of these | **Stays.** Browsers let a person's own bookmarks past a page's rules. A script can't make one, only talk somebody into it |

`Clear-Site-Data` would add nothing: what it clears isn't used here.

What's left is a script that waits in the ten minutes after somebody has shown who they are. **Proposed:** adding or removing a way in, new recovery codes and closing an account ask every time, with no ten minutes, and the answer counts for that act alone. Those are what would give an account away for good.

**Alone.** The id is the name in `Auth:PublicUrl`. Foyer shows its sign-in only there. Opened by IP address or another name, it says where to go.

When a home that runs alone changes its address:

1. Running Foyer says what will happen: everyone's passkeys stop, and everything else stays.
2. It makes a code for each person, good for seven days at the new address, which the adults hand out. Passwords and recovery codes work there too.
3. At the new address each person makes a new passkey. The old is shown as "for the old address", and removed.
4. Google and the others need the new return address first. The page says which.

If the address was lost before anyone did this, recovery codes, a password or the command on the server work at the new one. Browsers have a way for one address to vouch for another (related origins). Chrome and Safari have it, Firefox was still considering it in January 2026, and the old name has to be kept running. It's no plan to rely on.

**Without `https` or a name there are no passkeys.** Foyer needs both already, for phones.

## A home on Entra ID

**Nothing it can see changes by updating, but what checks its tokens does.** OpenIddict asks for a newer version of Microsoft's IdentityModel packages, and those are the same ones that check Entra ID's. All seven go from 8.19.2 to 8.23.0 together: some of each, as it first was here, can refuse a good signature. `TokenLibrariesTests` holds them to one version. **So a real sign-in with Entra ID is tried before the first deploy that has this.**

Otherwise nothing does. `Auth:Authority` is set, so Foyer's provider isn't there: no pages, no routes, no keys made. The rehearsal of a deploy (`scripts/rehearse-deploy.sh`) and a test hold that: the sign-in, the kept session, the roles and the routes are as before.

Three things it may take, each by itself:

1. **Assistants from Foyer.** Foyer gives their tokens, and the person signs in through Entra ID as always. One registration is enough, and the subject is theirs. The API then takes tokens of two issuers, and `SignInRules`, which refuses a known subject from another issuer, has to know Foyer's own for the person it has just signed in.
2. **A passkey to confirm.** Somebody adds a passkey on `/account`, and sensitive things ask for it. It doesn't sign them in. If it did, somebody shut out in Entra ID would still get in with it.
3. **Changing over** to Foyer's accounts, with Entra ID as one way in beside passkeys.

Changing over, on Running Foyer, fresh, by who runs it:

- **It shows first** who will have which account, who's an adult and who's a child. Roles are taken from the memberships, and any that differ from what Entra ID last said are listed to be settled.
- **Each person's subject stays as it is**: the account is made with the very `sub` that's in `home.people` today. That isn't only tidy. Many columns hold that text and not a person's id: most of Mise's "by" columns and its votes, the garden's four tables of who was told, `sent_changes.sent_by`, Feeding's old chats (`PersonColumnsTests` lists them). With the same subject none of them has to be touched, and what waits on a phone is still theirs to send.
- **The row in `home.sign_ins` is changed, not added to**, as a person may have only one: Foyer's issuer, the same subject, no `object_id`. The Entra ID issuer and `oid` become the account's first method. Issuer, subject and `oid` as they were are kept in `accounts.changed_over`, which is what putting it back reads.
- **Three more places hold the issuer or the `oid`,** and change in the same transaction: `home.merges` (`by_issuer`, `by_object_id`), or a merging couldn't be undone by who did it; Prospera's `people`, until it goes by `person_id`; and its `start_agains`, by which somebody's own copy is known as theirs.
- **`kept_sign_ins` are ended,** not changed: they hold Entra ID's tokens.
- **Everybody signs in once more**, the same way as ever, and is then offered a passkey.
- **From then on** people are put out in Foyer. Shutting somebody out in Entra ID only stops that one way in. The page says so, and it has to be ticked.
- **It can be put back**, on the page or by a command, for everyone who still has the Entra ID method. Those who came later are named first, as they'd have no way in.

It needs Prospera to know people by `person_id` (ADR-0014, step 6). It knows them by issuer and `oid` today, and Foyer's token has another issuer.

**Where a subject does have to change,** keeping it isn't enough: a new account in somebody's place (step 8 below), a home that moves into a shared Foyer where somebody has an account already, a provider whose subjects can't be chosen. Entra ID gives one person another `sub` in each registration, so that isn't rare. ADR-0028's step 6b sees to it: those columns become the person's id, in every part. What stays a sign-in's is `sign_ins`, `kept_sign_ins`, `sent_changes.sent_by` and `merges.by_*`, and the list above says what changing over does with each. So step 8 waits for 6b. Changing over doesn't need it, as no subject changes, though in the order below it comes after.

In the settings, Entra ID stays where it is and `Auth:Own` is added. That alone changes nobody's way in. The first two in the list above have a switch each on Running Foyer.

A home on **Keycloak** has all the same choices.

## Assistants, the phone app and API clients

**Assistants**

- `/mcp` names Foyer as its authorization server. The scope is `assistant`, as now. A token is for `/mcp` alone (RFC 8707), and for one home by its `home`. Which home is asked as they agree.
- **Foyer shows its own page to agree**: which assistant, for whom, in which home, and that it starts with nothing. What it may do is then asked as in ADR-0006.
- **The list.** Claude gives its own address as its name: a metadata document. Foyer ships a list of such names with their return addresses, each checked by hand from its maker's documentation, and never fetches one as somebody signs in. Claude uses this way only if the provider says it knows such documents (`client_id_metadata_document_supported`)
  and takes public clients (`none`). We'd say so, and refuse any that isn't on the list. That has to be tried with the real ones.
- Registering by itself (RFC 7591) isn't offered: anyone could add clients, and MCP calls it deprecated.
- Once OpenIddict has client metadata documents, the list becomes a choice: only those listed, or any, with its address shown large.

**The phone app.** [Its plan](phone-app.md#signing-in) has Foyer give the app a code tied to a secret that only the app has. That is the code flow with PKCE, which OpenIddict now does. The app is a public client, signs in through the phone's own browser, and swaps its token once for a kept session. Its key for timers stays as planned.
With Entra ID it works the same way, as Foyer's provider asks Entra ID.

**API clients.** Somebody makes a token on `/account`: a name, one home, what it may open, look or change, and an end of a year at most. It's shown once and kept hashed (OpenIddict's reference tokens). It can never do more than its person, and nothing that asks again. A program that's nobody's has client credentials, made by who runs Foyer, with the narrowest scope (IDN-040, 041).

## Keys

| | Alone | Shared |
|---|---|---|
| Signs tokens | In `accounts.signing_keys`, encrypted with the keys in the volume `foyer-keys` | In the host's key service, which signs and never gives the key out |
| Closes cookies, codes, app secrets (data protection) | The volume `foyer-keys`, as now | In the database, wrapped by the key service |
| New one | Every 90 days by itself | The same |
| The old one | Shown for 14 days more. Tokens live ten minutes | The same |
| If one got out | `foyer new-keys`: a new one at once, the old forgotten, everyone signs in again | The same, by two people, and practised |

- A new signing key is published a day before it's used, so every container knows it. OpenIddict doesn't make or change keys by itself: that's ours, with a test that goes through a change under load, in both arrangements.
- The app secrets are closed with the same data protection keys as the cookies, under a purpose of their own.
- **Backups.** The database without `foyer-keys` still has every account: passkeys are public keys, passwords and recovery codes are hashes. Lost are the sessions, the authenticator apps' secrets and the providers' secrets. The signing key is made anew. The guide already says to keep the volume.
- **A backup that's put back** brings back sessions that were ended and methods that were removed. So putting one back ends with `foyer end-sessions`, and the guide says to look at the methods.

## Mail

Alone, mail is a choice: a server, a name and a password on Running Foyer. Foyer says which of these it goes without.

| What | With mail | Without |
|---|---|---|
| First person | – | The server's code |
| Inviting | They send the link themselves, as it is now planned | The same |
| Confirming an address | A code | No address is asked for |
| "Something changed on your account" | Mail, and the devices | The devices and the bell |
| Lost everything | Seven days' wait | Another adult, or the server |
| Support, closing an account, a copy that's ready | Mail | The bell |

Shared, mail is needed. It comes from a name of its own with SPF, DKIM and DMARC. Mails have no pictures or trackers, say nothing of a home, and never hold a link that signs somebody in by itself: it needs the browser that asked, or a code typed in. Changing an address tells the old one, whose "This wasn't me" holds the account for seven days.
Push already goes without mail. It's the better messenger for a home alone, so setup asks each person to turn it on.

## Threats

| Threat | What's done |
|---|---|
| A copy of the sign-in page (phishing) | Passkeys don't work on it. An app's code does, for that minute: so passkeys first, each code once, and sensitive things ask again |
| Passwords from another site's leak | No password works alone. Breached ones are refused. Limits |
| A stolen mailbox | Seven days, every device told, another adult asked. Never fresh |
| Talking support round | Support can't do it |
| Somebody signs up first with your email, and waits | Nothing exists until the mail is confirmed, in that browser. Nothing is joined to an unconfirmed account |
| A provider that says whatever email it's told | Email joins nothing |
| A stranger takes the username in `Foyer:RunBy` | Only the subject counts |
| A stolen cookie | `HttpOnly`, `Secure`; ten minutes; the list, and ending it; asking again. Cookies tied to the device (DBSC) are experimental in .NET 11, and looked at later |
| An unlocked phone | Asking again, with a fingerprint |
| One home reaches another | The home is a signed claim. A session and a token are for one home, and the database keeps the rest apart (ADR-0028) |
| A script gets into a page | It's on the same origin as signing in. A strict policy there, no uploaded file as a page, and asking again. See "Addresses" |
| A page left open from before switching | It says its home, and what it sends is refused |
| A child, or one parent's home, reaching another | A recovery counts in the home that did it. Others ask |
| An adult who leaves in anger | They can't open another's account. The last confirmed adult can't be put out. Who did what is shown |
| An assistant's address made to look like a known one | Only those listed, with exact return addresses |
| Signing somebody in to the thief's account (login CSRF) | State, nonce and PKCE, antiforgery on every form, and the name is shown after signing in |
| The open first page of a new home | It needs the server's code. Shared, there's no such page |
| Trying names to see who has an account | The same answer, work and waits for a name nobody has |
| Reading the database, or a backup | Hashes, and encrypted secrets with the key elsewhere. Passkeys are public |
| The signing key gets out | A new one at once. Shared, it can't be taken |
| Somebody is locked out on purpose | Waits are for a name and an address together. They never hold a device the account has signed in on, a passkey, or a recovery code tried from elsewhere |
| A fault in a library | Versions watched each day by GitHub, a new build within two days for a bad one, and a way to turn any one method off without a build |
| The logs | Reason codes and an account's id. Never an email, a code, a token or an address in full (IDN-051) |

An account's history keeps the kind of device and a shortened address for 90 days.

## What's tested from outside

Before anyone can sign up by themselves, by a firm that hasn't worked on it, with the code in hand:

1. Every way to recover, and each step of it out of turn or twice at once
2. Joining sign-ins, and accounts made ahead of their owner
3. From one home to another: tokens, switching, pages left open, children in two homes
4. From a script in any page to signing in and `/account`, which are on one origin
5. OpenIddict as we set it up: the published OAuth attacks, and a conformance run
6. Sessions: what ends when, and what's left afterwards
7. Asking again: whether any way round it exists, by the API too
8. Telling who has an account, by words or by time
9. The limits, from many addresses
10. Support, by really ringing and pleading
11. The three repairs to Identity

Then a published address for anyone who finds something, and the test again at each large change. Foyer's own suites cover each row of the threats table with a test that names it.

## In this order

Each is a pull request or two, deploys alone, and is off until said. **Until step 9 a home that runs today sees nothing of it.**

**What has to be there first:**

| Before | This |
|---|---|
| All of it | `people-3-sign-ins` and `people-4-merging` merged |
| Step 3 | ADR-0028's step 2c: the membership decides who's in and as what (ADR-0014's step 7) |
| Step 8 | ADR-0028's step 6b: who did something is kept by person and not by sign-in |
| Step 11 | ADR-0014's step 6: Prospera knows people by `person_id` |

| | What | It's finished when |
|---|---|---|
| 1 | **The tables and the methods.** Schema `accounts`, Identity's stores on it, the three repairs, `foyer` as a command. No pages | A made-up authenticator signs in, a code works once, and nothing readable is in the tables |
| 2 | **Foyer as a provider.** OpenIddict, keys and their changing, `Auth:Own`. `RunBy` and `FirstIn` by subject | Today's pages and API work with it in both arrangements, and a key changes under load |
| 3 | **Passkeys, and the first person.** The sign-in page, the server's code, a username for everyone, `/account` | A new home begins with no outside provider. Tried by hand on an iPhone, an Android phone and a computer, and from the home screen |
| 4 | **Recovery codes, and a password with an app.** Breached passwords, and **the waits, for app codes and recovery codes too**: until this step nothing but the request limits holds either back, so neither may have a page before it | Each rule in "Ways in" has a test. A stranger's wrong tries never hold up a known device, and a name nobody has can't be told from one somebody has |
| 5 | **Sessions.** The list, ending one or all, in a second or two | The same for a home on Entra ID |
| 6 | **Asking again**, on everything in the table. Off for Entra ID | The test that lists the methods |
| 7 | **Inviting, to one home that's named in it, and children's accounts**, with "I have a code" | A family of five is in, with no mail |
| 8 | **Recovery alone:** the notices, the waits, "This wasn't me" and the way back after a recovery that wasn't the owner's, a new account in somebody's place, `foyer let-in` | Every row of the right-hand column, and every way to stop it |
| | **Then getting-started says to use this, with Entra ID and Keycloak as other ways.** Here a home that runs alone has all it needs. It waits for 8, and so for 6b in every part | |
| 9 | **Assistants from Foyer**, API tokens. Also for a home on Entra ID | Claude Code and Claude on the web connect to a test Foyer |
| 10 | **Google, Microsoft, Apple, one's own**, and joining | Against stand-ins. Then each once by hand, with an account made for it |
| 11 | **Changing over from Entra ID**, and back | The rehearsal: over, back and over, with nothing lost. Every column that names somebody still finds the same person |
| 12 | **Mail**, and recovery by it | The left-hand column |
| 13 | **Many homes**, with ADR-0028: a session and its tokens for one home, "Which home?", switching, a child in two. One address and one client, as before | The two-household test, with tokens. A token from before a switch is refused within two seconds, in both arrangements. Somebody in two homes has "Switch home", the home's name in the menu and "Which home?"; somebody in one has none of them, also when they've left a second home or haven't accepted an invitation to one |
| 14 | **Support's page, open sign-up and its limits**, still shut. "Make an account" is then the hosted first page | The limits hold from many addresses |
| 15 | **The outside test**, what it finds put right, and then `open` is allowed | Nothing serious is left |

9 doesn't need 3 to 8, so it can come straight after 2 if assistants matter most. The phone app needs 2 and 5.

**Size:** large. Steps 1 to 8 are most of it, and 8 and 15 are where not to hurry.

**Built:** 1, 2 and 4, and of 3 all but trying it by hand on real phones. How 2 came out, where the plan left it open:

- Foyer has no client secret to set or lose. It proves itself to its provider with a word made from `foyer-keys`, good for two minutes.
- Four addresses are public while it's on: `/connect/authorize`, `/connect/token`, `/.well-known/openid-configuration` and `/.well-known/jwks`. And `/signout`, which is Foyer's own button and ends the account's session in that browser too: Foyer's cookie may be over before the account's is, and asked to sign in first, they'd be signed straight back in. It takes only a form of Foyer's own.
- A container reads the keys again when it uses them and they're a minute old, and at once for a token that names one it hasn't seen. So `foyer new-keys` counts within a minute everywhere.
- A refresh token is good once. Used again within two minutes it's taken for an answer that was lost; later it ends that sign-in.
- Who's an adult is what `home.memberships` says, and nothing else (`PlaceHere`, `TokenSays.LeftToTheHome`; ADR-0028, step 2c). Somebody with an account and no place in the home is nobody there. It's asked on every request and never believed from a cookie. An adult says it on a person's page, and what a sign-in was before no longer writes over it.
- The issuer is `Auth:PublicUrl`, and `home.sign_ins` keeps the issuer beside the subject. **So a changed address has to change those rows too**, or nobody is known. That belongs to "When a home that runs alone changes its address".

How 3 came out:

- **The addresses added**, each there only while it's on. Public: `/sign-in` and, under it, `/other`, `/passkey` (what the browser is to ask for) and `/forget` ("I'm not Alex"); `/welcome` and, under it, `/name`, `/passkey` and `/passkey/ask`. Once somebody has an account, everything under `/welcome` sends to `/sign-in`, and before that `/sign-in` sends to `/welcome`. `/account` and what's under it ask for the account's own session, and no token opens them.
- **A way that isn't built yet isn't offered.** "Use a password instead", "None of these work" and changing a username came with step 4, and "I have a code" on the sign-in page comes with step 7.
- **Nothing is written for the first person until their passkey is there.** What they've typed waits in an encrypted cookie. Then, in one transaction, Foyer looks again that nobody has an account, uses up the code, and makes the account, the passkey and the person. Of several who get that far, one gets in.
- **Who runs Foyer** is whoever used the first code: their account is marked, as a subject nobody sees can't be typed in `Foyer:RunBy`. That setting still works, and either is enough. On the server `foyer runners` lists the marked, and `add` and `remove` change them by username; the last can't be removed. No page gives the mark. It counts only while they're an adult in the home, and never for an assistant.
- **If somebody of that name is there as an adult and has no sign-in**, as in a home that was on another provider, the first person is them. Never a child, and never somebody who signs in.
- **Asking every time** is one place, `AskAgain.GoodFor`, with no time at all for the four acts. The question is made for one act in one session, and its answer is refused for any other. What a browser makes a new passkey from is only given after that.
- **Removing a way in** ends the account's other sessions, and the other devices forget whose they are. The last one can't be removed.

How 4 came out:

- **The addresses added.** Public: under `/sign-in`, `/password`, `/numbers`, `/code`, `/lost`, `/at-home`, `/nothing`, and `/invitation` with its `/passkey` and `/password`; and `/welcome/password`. Under each `/password` that makes one are `/app`, `/square`, `/numbers` and `/none`. A test lists them all.
- **Recovery codes are kept only once one has been typed back.** Until then they're in an encrypted cookie in that browser, and the old ones still work. Whoever has none yet sees that page before anything else of Foyer.
- **A password and its app are saved together**, when the app's first numbers are right. Before that both are in such a cookie too.
- **The wrong tries** (`Attempts`) are counted before anything is checked, so that many at once count as many, and a right one is taken off again. Five are free; then one minute, five, 15, and an hour each time, until a day goes by with none. They're counted for a name at an address (for IPv6, its /64), or for a name on a device that has signed in with it: a stranger can't hold that one up. A hundred a day for one name, from everywhere, holds a password on other devices only, and `/account` says so. Twenty different names an hour from one address. Recovery codes wait by the first and third. Passkeys never wait.
- **A name nobody has** costs the same work: one slow hash for a password and ten for a recovery code, however many are left. Two are worked out at a time in a container, so that guessing can't take the whole computer; what waits for it is passwords and codes, and never passkeys.
- **Coming back by a code** puts the password and its app aside, and no session from before it stands meanwhile. The session it gives opens nothing but making a new way in, then ten new codes, and then **"Is anything lost?"** (`/account/lost`): each passkey by name with when it was last used and "Remove" to tick beside it, "Sign out everywhere else", ticked, and "Done". Nothing counts before that. Removing one ends the others whatever is ticked. Only when nothing was removed and the tick taken away do they stand again. It has half an hour, and an invitation the account made waits meanwhile; see "A code from paper, and who else has what".
- **What's taken away takes with it whoever was using it.** Signing in, removing a way in, changing a password and coming back each lock the account's row and look there again, in the transaction that saves. So a sign-in that was under way when its passkey went gets no session, and a page opened before saves nothing. The codes an account made end with it too, as they do when one place is signed out from the list. So does its word for somebody who has used one and is still waiting for their place: that account goes.
- **Leave to choose a password** is asked for by itself, lasts ten minutes and ends with the password or on any other page of the account. `/account` says for two weeks that a way in was added.
- **The pages for signing in** have an allowance of their own for an address, as large as the one for everything signed out, and ask the database nothing until there's something to ask about.
- **Breached passwords** are asked about with five characters of a hash and with padding, for three seconds at most. `Auth:AskAboutPasswords=false` turns that off. Found at a later sign-in, the password has to be changed before anything else.
- **Another adult** lets somebody back in from that person's page: a code, good once and for seven days, typed at `/sign-in/invitation`. Whoever made it has to be a confirmed adult still when it's used. The new account takes the place, with what was shut to the old one still shut, and nothing it had been let into. Being marked as running Foyer doesn't follow. The accounts and the home have a connection each, so the account is saved first and says what place it has still to take (`LetBackIn.SettleAsync`). Cut short, it's put right by their next page or by the next start; refused by then, the account goes, as it was never anywhere, and the code is good again. What the home would refuse is looked at before that, when it's made and when it's used, and the adult is told why. Then an adult is asked whether it's really them (ADR-0014).
- **Left for step 8:** with the notices, offering to let somebody back in at all (`LetBackIn.Offer`, off in the code), the day's wait, the second adult and the 30 days; telling the account's other devices, "This wasn't me", the three days afterwards, and `foyer let-in`. The pages don't promise any of them yet.

How 5 came out, for Foyer's own accounts:

- **Ended is out in a second or two**, in every container, by cookie and by token. What's given under a session is good by itself for minutes, so the front writes the ended session's id into `home.ended_sessions`, which every container can read, and each asks for that list at a request and keeps it a second. A quiet Foyer asks nothing. A row goes after an hour and a half, when nothing given under it is good any more.
- **It's said after it's saved**, as it's another connection. Cut short between the two, or with the database away, whoever was put out is out at the next renewal, in ten minutes at most.
- **`/account/signed-in`** lists each place by what people call it ("iPhone, Safari"), this one first, with "End" beside the others and "Sign out everywhere else". Ending one makes that browser a stranger's again. It isn't asked again who they are: what a thief could do with it is undone by signing in.
- **After a recovery** the others are out at once, and in again at once if nothing was lost.
- **A live page is cut off** when its session ends, and so is a picture that goes on (`EndedSessions.GoOnAsync`). It's asked who it is once, as it's opened, so the front remembers which session each was opened with. Every part's go through the front. With several fronts, another one cuts off its own when it next reads the list, at its next request.
- **Left:** the same for a home on Entra ID, whose sessions end with the hour as before; and assistants in the list, with step 9.

How 6 came out, for Foyer's own accounts:

- **The list is on the methods themselves** (`[Fresh(...)]`, and `[FreshSometimes(...)]` where only some uses need it, such as making somebody an adult). A test has it by name. The API refuses by itself, with 401 and the words of RFC 9470 (`insufficient_user_authentication`, `max_age`), and the pages ask because it did.
- **When they last showed who they are** is `auth_time` in the token. Showing it again changes the session's time, not the session.
- **A page opens again by itself. A form is kept and shown** (`/go-on`, a strict page): "Thank you. It hasn't been done yet", and a button. It's kept closed in their own browser for 15 minutes, for that person in that home. One too long for a cookie, or with a file, is lost, as when a session ends.
- **Where a part is in another container,** the front says with what it passes on that it came from outside (`OwnCall.FromOutside`). Without that, whoever opened Prospera there was never asked.
- **Lumen** may look at Prospera when the person showed who they are within 12 hours, and does none of the acts in the list. **An assistant from outside may read Prospera if an adult let that one do it**, as in a home with any other provider. It's off to begin with. Turning it on asks "Is it still you?", both where that assistant is let in to Prospera and where Prospera itself is told that assistants may look. It's in the list of what each assistant may do (`/assistants`), and is ended there. Once let in it isn't asked again, as nobody is there to ask. All the other acts in the table stay shut to it. The owner may still choose to shut assistants out of Prospera altogether.
- **Off for a home on Entra ID, and it stays off.** There's no switch for it until somebody can try it with Microsoft's own sign-in.
- **Not asked, as they aren't in the list:** connecting Home Assistant, disconnecting anything, agreeing to a new recipient, starting Foyer again.

**To prove early**, as throwaway work, as each could change the plan:

1. Passkeys from the home-screen app on an iPhone. *(In step 3, or sooner by hand. Easier than it was: it's all one address now.)*
2. Foyer's containers talking to their own provider behind a proxy, split.
3. OpenIddict taking new signing keys while it runs.
4. Claude with a provider that says it knows metadata documents and takes only listed ones.
5. A passkey and a password with an app begun in the same browser. An open issue says Identity keeps both in one cookie, so they can overwrite each other.

**What 2, 3 and 5 showed**, tried on 2 January 2027 with a throwaway program. None changes the plan:

- **2 works**, with neither container able to look up the public name: a page, a part's page, a sign-in begun at a part, and a part renewing one. The containers' own calls go to the front's inside address and say the public one, and the front takes the public one for the provider's addresses.
- **3 works**: with new keys put in under 12 workers, no renewal failed. A few API calls were refused in the moment before a container had fetched the new key. So it's published a day ahead, and after `foyer new-keys` the containers have to fetch it at once.
- **5 happens, both ways**: asking for a passkey made the browser forget whose password was right, and beginning with a password made the passkey's answer fail. So Foyer uses Identity's checking of passkeys, and keeps what it asked in a cookie of its own, not Identity's `SignInManager`. Identity would also take one answer twice from whoever copied the cookie: Foyer writes down what was used.

## Sources

Read on 2 January 2027. Check them again before each step.

- [Passkeys in ASP.NET Core 11](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/passkeys/?view=aspnetcore-11.0), updated 1 December 2026: made for Identity only, makes aren't checked, set `ServerDomain`, addresses under it are accepted unless told otherwise
- [Identity's own tokens](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/identity-api-authorization?view=aspnetcore-11.0), updated 4 December 2026: not JWTs, and not meant as a full identity provider or token server
- [What's new in ASP.NET Core 11](https://learn.microsoft.com/en-us/aspnet/core/release-notes/aspnetcore-11), and [Identity's open passkey issues](https://github.com/dotnet/aspnetcore/issues?q=passkey+Identity+is%3Aissue)
- [OpenIddict's releases](https://github.com/openiddict/openiddict-core/releases): 7.10.1 of 3 December 2026 is the newest finished one, .NET 11 since 7.9.0, 8.0 in preview. Its licence is Apache 2.0, by [its repository](https://github.com/openiddict/openiddict-core) and its packages. [Keys](https://documentation.openiddict.com/configuration/encryption-and-signing-credentials), [tokens](https://documentation.openiddict.com/configuration/token-storage),
  [metadata documents](https://github.com/openiddict/openiddict-core/issues/2552) and [registration](https://github.com/openiddict/openiddict-core/issues/2404)
- [Keycloak's releases](https://www.keycloak.org/docs/latest/release_notes/index.html) (26.8; passkeys supported since 26.4; metadata documents experimental), and [its memory](https://www.keycloak.org/high-availability/single-cluster/concepts-memory-and-cpu-sizing)
- Microsoft External ID: [providers](https://learn.microsoft.com/en-us/entra/external-id/customers/concept-authentication-methods-customers) and [second steps](https://learn.microsoft.com/en-us/entra/external-id/customers/concept-multifactor-authentication-customers), updated 18 December 2026
- [NIST SP 800-63B-4](https://pages.nist.gov/800-63-4/sp800-63b.html): passwords, limits, codes used once, recovery codes of 64 bits or more kept hashed, telling people of a recovery. We're laxer in one place: a session may last 30 days, where it says an hour without use and a day in all
- [WebAuthn Level 3](https://www.w3.org/TR/webauthn-3/), a Recommendation of 25 August 2026, its opening part, and [related origins](https://web.dev/articles/webauthn-related-origin-requests)
- [Which claims to go by, Microsoft](https://learn.microsoft.com/en-us/entra/identity-platform/claims-validation) and [Google](https://developers.google.com/identity/openid-connect/openid-connect): never the email
- [MCP's authorization](https://modelcontextprotocol.io/specification/2026-07-28/basic/authorization), version of 28 July 2026, and [how Claude signs in](https://claude.com/docs/connectors/building/authentication.md)
- [Pwned Passwords](https://haveibeenpwned.com/API/v3)
- Forge: `platform-identity-oidc` 2.0 and ADR-1002

Not looked up, and from general knowledge: Apple's rules, what Microsoft answers to `prompt=login`, Keycloak's licence, the Public Suffix List's terms, a library for mail and one for the browser's small sum, how passkeys behave in a home-screen app, and what the law asks about children.
