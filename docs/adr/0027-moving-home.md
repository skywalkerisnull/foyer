# 27. Moving home

1 January 2027. Status: accepted

## Context

A family that moves kept one Foyer for two homes and could only overwrite the first. Saying where home is, which puts right a mistake, removes the weather written down there. Things, jobs and beds could be deleted and not ended. Changing the home's time zone changes what time everything already written down says it happened, as moments are kept in UTC and shown by the clock in the settings.

## Decision

**A home is a place the same household lived in, with dates.** `home.homes` has each one's name, place, climate, the clock it went by, and from when until when. It isn't another household (that would be another Foyer): nobody gains or loses what they may see.

**Nothing changes until somebody says they've moved.** `home.moves` keeps where to and the day they mean to. Everything that would change can be looked at any time. Pressing changes it over as of that moment, whatever day was planned. What they were shown is what's changed: if another adult has changed the move since, it's refused.

**Any adult may change it over, and any may take it back,** for two weeks or as `home.move_take_back` has it, to the end of the last day. Taken back means they hadn't moved yet: the move is to come again. What's been added since stays. Only the latest can be taken back.

**Where home is stays in one place.** `weather_place` and the settings say where home is now, as everything reads them. The home's own row is written down as they leave it, with where its weather came from, and that's what taking back puts there again.

**The weather written down stays where it is.** It's the weather where home was that day, so nothing is moved or marked. An answer from the weather service goes back a week, and what's before the move in it is left out. Putting right a place, changing the source and stopping the weather take only what's been written down since they moved in.

**Home Assistant goes quiet at a move.** Its sensors are the other house's until someone says what it has in the new one. A home that asked Open-Meteo goes on asking, of the new place. One with no weather isn't given any.

**The services Foyer uses stay as they are.** They belong to the Foyer that's running (ADR-0019), which goes where the household goes, so a move changes and forgets none of them: not the keys, the camera's address nor the name Coles' search is asked under. The camera and the weather station stand in the house and may have another address in the next, so whoever runs Foyer is told to look at each, after the move. Nobody else can open those pages, so nobody else is told.

**What it's usually like there is learned before the day,** so that the planting months and frosts can be looked at. It's asked of Open-Meteo only by a home that asks it already, and sent only the place, to about 10 km. The page says so.

**Assistants can't read or do any of this.** It tells where a family will be and when the house is empty.

## What the apps do

**An app says what it would do, and does it itself.** It registers an `IMovesHome`: what to ask about, what would change, changing over, putting it back, what the new home needs and what was left with the old one. The pages are the shell's, so the kitchen has the dishwasher from one app and nothing of which app it's from.

**What doesn't come is marked, not deleted.** It gets the move's id in `left_with`. A query filter hides it from everything else in the app, so a list, a job, a reminder or an assistant that knows nothing of moving is right without being told. Only the old home's own page asks for it, and a paper left with a house can still be opened. Taking the move back takes the mark off. Names that had to be unique are unique among what they have now; one used again meanwhile comes back as "Long bed (Gullhaven)".

**Unanswered counts as coming**, as that changes nothing. What's part of the building, outdoors or in the ground is guessed to stay, and shown as chosen before the day.

| App | Ends or is put away | Goes on |
|---|---|---|
| Tablinum | Things that stay or are gone, with their papers, rooms and jobs. Jobs, work and papers of no thing, as they were the house's. The bins, as they're the council's. People they won't call any more | Everything else. A round of several things goes on for those that come |
| Potager | The map. Beds that stay, and what's growing in them ends that day. Standing supports. Lawns and hedges, with the chores and records of those, of a bed that stays or of the garden as a whole | Beds that come, off the map until they're placed. Harvests, seeds, sprays. A wicking box learns its water again. Chores for a bed that comes. Months change for another climate, but not those somebody typed |
| Mise | Takeaway places that don't deliver there | Everything else. The plan, with what's cooked ahead for the new home. The shopping list with all that's kept of it: what was got, what's at home, where a list began again, what went to Coles. It's the family's food and not the house's. Which Coles is asked, never guessed |
| Feeding, Prospera | Nothing | Everything. What's the old home's in Prospera is for the person to close |

**Home first, then each app.** Each has its own data and may run in its own container, so it can't be one transaction. Pressing changes home, then asks each app. One that's off, closed to whoever pressed, or not running does it by itself within a minute of running, and the page says which haven't. Each does it once however often it's told, and reads which move it is from home's tables, never from whoever asks. A move that was taken back is put back everywhere before it can be made again or called off.

**A bin that goes by the home's usual day** keeps that day when it's left, so that taking the move back is right after the next home has said another.

**What was added since is the new home's.** Only what was there at the moment of the move is left with the old one, and taking back touches nothing else: a bed placed again, a job changed by hand or months typed since stay as they are.

## What there is to do

`home.moving_jobs` has the jobs of a move and who to tell, on `/moving/jobs`. Foyer writes to nobody: it keeps the list. Some to start with are offered as boxes to tick and added by their key, once each. One of those follows the day of the move until somebody gives it its own. They stay through changing over and taking it back, and go when the move is called off.

Jobs with a day, and the day itself, are on the calendar for adults. Each adult can turn off the jobs or all of it for themselves (`home.on_calendar`, `home.calendar_moving_jobs`; ADR-0010): it's Foyer's own, so it has a switch as an app has. The switches are shown once there's a move. An assistant isn't told, as with the rest of moving.

**Who sends the bills** is offered from Prospera (`IMovesHome.TellAsync`): a name, never an amount. It's only offered to someone who may open Prospera, and a job that came from there keeps saying so, so that it's hidden from everyone else in the list and on the calendar, even when it was added by someone who could. What somebody types themselves is for every adult.

## One time zone for now

A place whose clock isn't the same as here on any day of the coming year is refused, in words, and a move never changes `home.time_zone`. Names don't matter: Melbourne and Sydney are one clock. It's looked at again on the day.

Each home's row has its own zone and its dates already, so what follows only adds. That's for later and isn't built:

- **The home's clock has a history, and records don't.** A moment is shown by the clock the home went by then. No record is given a zone and none is written again, so taking a move back is as safe as it is now.
- `IZones.Home` goes. In its place is a home clock that turns a moment into a day and time there, a day and time into a moment, and a moment into its day, each by the zone in force at that time. The compiler finds every use, and a test keeps other conversions out.
- Going east, clock times that never happened that day are refused with the reason. Going west, a time that happened twice is asked about.
- The day of the move is one day, of 24 hours give or take the difference.
- Medicine waits are counted in real hours, and the next time allowed is said by the clock where they are.
- Someone who chose their own zone is asked. One who goes by their phone follows it.
- In Feeding's API a zone that's empty or the home's own means the home's history, and any other means what it says. What's typed with no connection says which zone it was typed in.
- Cooking steps that are to come are set again to the same time on the clock. A date with no time never moves.
- Changing the zone in Settings stays what it is: putting right a mistake, which moves the past too. It says so and points to Moving home.

## Consequences

- Until then a family crossing zones has to wait, or put up with the old clock.
- Whoever adds a table that belongs to a house, and not to the household, gives it `left_with` and its app's filter, and says so in the app's `IMovesHome`.
- An app that's turned off isn't asked about. Its guesses count, and can be taken back with the rest.
- Two homes at once aren't in this. A holiday house isn't a move.
