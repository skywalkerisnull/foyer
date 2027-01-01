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

**What it's usually like there is learned before the day,** so that the planting months and frosts can be looked at. It's asked of Open-Meteo only by a home that asks it already, and sent only the place, to about 10 km. The page says so.

**Assistants can't read or do any of this.** It tells where a family will be and when the house is empty.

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
- Later changes (what each app does with a move, and moving jobs) are further groups in what's shown before the day, each with what it ends and brings back.
- Two homes at once aren't in this. A holiday house isn't a move.
