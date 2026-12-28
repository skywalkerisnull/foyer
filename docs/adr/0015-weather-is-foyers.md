# ADR-0015: Weather is Foyer's, and only a rough place goes out

**Status:** proposed with the garden plan, 28 December 2026. Numbers 0012 to 0014 are taken on branches about to land.

## Context

The garden needs the forecast for spraying, frost and its wicking boxes. The calendar and Home will want it. Foyer is on the internet and knows where a family lives; a weather service needn't.

## Decision

- **The base fetches and keeps weather**; a part reads it through `IWeather`, answered by every container from `home`. A part never fetches weather itself. What a part concludes from it is the part's.
- **One place for the household, chosen by an adult** from a list of towns kept in Foyer (GeoNames, CC BY 4.0), or typed. There's no place in the code or the image's configuration. Until one is chosen nothing is fetched.
- **What goes out is the place to 0.1 of a degree and its height to 50 m, and nothing else**: no name, address, key, cookie, referrer, trace, time zone or Foyer's address. The `User-Agent` is `home-weather/1`. The forecast is no finer
  than that, so nothing is lost. The place page says exactly what's sent.
- **From the household's own Home Assistant first, where it's connected** (ADR-0009): an adult picks one of its weather entities, and nothing about where home is leaves the house. Otherwise Open-Meteo. The pages say which is in use. With Home
  Assistant connected and nothing picked, nothing is asked of anyone: Open-Meteo is never assumed.
- **Open-Meteo beside Home Assistant only when an adult ticks** "Fill in what Home Assistant doesn't have from Open-Meteo". It's off to start and says what is sent. Home Assistant's figure comes first, figure by figure.
- **Sensors at home come before any forecast, for what has already happened.** An adult may pick one each for rain fallen, wind, gusts, temperature and humidity. Foyer reads their last day by the hour from Home Assistant's history. Rain is from a
  gauge that counts up (`total_increasing` or `total`): a drop of a tenth or more is a new start, as Home Assistant takes it, and less is noise. What falls while it's
  unavailable is counted when it's back, and the hours between are nought, so the forecast doesn't add it again.
- **A sensor is believed up to when it last reported** (`last_reported`; `last_updated` on versions without it), since Home Assistant goes on giving the last state of one that died. Three quiet hours put everything since in doubt and the forecast is used
  there, for rain too: some integrations report only a change, so a dry gauge and a dead one look the same. One quiet for 12 hours, or a gauge for a week, is named, "hasn't reported since". In a long dry spell that names a good gauge, and
  a forecast's rain that never fell can stand for the days it was quiet.
- **A forecast without now in it is refused**, and the last good one stays. One the entity can give (`supported_features`) but didn't this time isn't one it hasn't: the hours or days kept before stay.
- **What a source doesn't give is null, never nought**, and a rule that needs it says it can't tell. A day has a figure only when no more than one of its hours lacks it: part of a day's rain isn't its rain. A unit Foyer doesn't know is refused, the Beaufort scale
  among them, since a step of it is a range.
- **Evapotranspiration isn't in Home Assistant's forecasts.** Without Open-Meteo it's worked out from the day's lowest and highest temperature (FAO-56, equation 52) and marked as rougher (`Et0Rough`).
- **Where Home Assistant has home is offered, already rounded, and used when an adult says so.** The exact place isn't kept, shown or logged. Home Assistant has no ten years past, so without Open-Meteo the adult picks the climate and may type the
  usual frosts; both can be empty.
- **Open-Meteo**, on its free terms for non-commercial use, without a key, every 4 hours (every hour when it fills in), through `SafeHttp`. Home Assistant is asked every hour. The Bureau of Meteorology's site and app aren't read by program: its terms forbid it and it refuses. Nothing is fetched by
  posing as a browser.
- **Kept in `home`**, hours and days, each with when it was fetched: a source can give one and not the other. **Old weather is shown with its age and never as now**; past a day old, anything that would act on it says it can't.
- **Failing is quiet**: the last good copy stays, it's tried again, and no page breaks. The pages say what's wrong: Home Assistant isn't answering, its token is refused, it's disconnected, or an entity by that name has gone.
- **The credit Open-Meteo asks for** ("Weather data by Open-Meteo.com", linked) is on every page that shows any of its weather, and so is the attribution Home Assistant's entity gives. `HomeWeather` carries it so a part can't forget.
- **Climate is a word an adult chooses**, suggested from the same place's past weather. No table of the Bureau's averages is kept in the code.
- **Tests never reach a weather service**: its client is swapped for one that gives invented weather, as every outside service's is.

## What was read, on 28 December 2026

- [Forecast documentation](https://open-meteo.com/en/docs): the eleven hourly figures asked for exist by those names, `cloud_cover` and `soil_temperature_6cm` among them. Rain, its chance, gusts and evapotranspiration are of the hour
  *before* the time given, so midnight's belong to the day that's ending. `timeformat=unixtime` answers in UTC. `elevation` corrects temperature for height.
- [Historical documentation](https://open-meteo.com/en/docs/historical-weather-api): a separate address, `archive-api.open-meteo.com/v1/archive`, with daily minimum, maximum, rain and evapotranspiration, from reanalysis (ERA5 and
  others). Daily figures **require a `timezone`**. Foyer sends `timezone=auto`, which has the service work it out from the point it already has, and never the home's.
- [Terms](https://open-meteo.com/en/terms): non-commercial use, "Personal home automation purposes" given as an example; under 10,000 calls a day; logs that may hold coordinates deleted after 90 days. They don't name the archive; the
  [pricing page](https://open-meteo.com/en/pricing) ticks it under Free. [Licence](https://open-meteo.com/en/licence): CC BY 4.0, with a link next to anything shown.
- Home Assistant's [REST API](https://contributors.home-assistant.io/core/internals/rest-api/): `POST /api/services/<domain>/<service>?return_response` puts the answer under `service_response` by entity; an action that fails answers 500. History
  needs `filter_entity_id`, a state carries `last_reported` and `last_updated` ([what they mean](https://www.home-assistant.io/docs/configuration/state_object/)), and it starts with the state it was in then. Its [weather entity](https://contributors.home-assistant.io/core/entities/weather/): **only `datetime` is required of a forecast's entry**. Temperature, rain, chance of rain, wind, gusts,
  humidity, dew point and cloud are each optional, and an integration gives daily, hourly or twice-daily forecasts as it can. Units are the entity's own attributes. [The action](https://www.home-assistant.io/actions/weather.get_forecasts/) leaves out what isn't
  there. Its [sensors](https://contributors.home-assistant.io/core/entities/sensor/) give the units and how a counter's drop is taken.
- **Not said there:** whether an hourly entry's rain is of the hour before its time or after. Foyer takes it as after, as a day's entry plainly is, so rain could be an hour out for an integration that means otherwise.
- [FAO Irrigation and Drainage Paper 56, chapter 3](https://www.fao.org/4/x0490e/x0490e07.htm): equation 52 and 20 to 25, with example 8 as the test. It "has a tendency to underpredict under high wind conditions (u2 > 3 m/s)" and to say too much where it's humid.
- [GeoNames](https://download.geonames.org/export/dump/readme.txt): CC BY 4.0, credit asked for, downloads by a program welcome. `tools/towns` was run once.
- [NOAA's solar equations](https://gml.noaa.gov/grad/solcalc/solareqns.PDF) for sunrise and sunset, checked against three days of the [US Naval Observatory](https://aa.usno.navy.mil/data/api)'s times.

## Consequences

With Home Assistant alone, weather is as good as the entity picked. Many have no gusts or chance of rain, some have days only, and what's lacking is listed where it's chosen. Forecasts by half-days alone aren't read.

Otherwise the weather service sees the home's IP address and a 10 km square, and keeps its logs 90 days. A household that wants better can run Open-Meteo itself and point `Weather:BaseUrl` at it, for the forecast and the past alike; only then may
the client reach an address inside the house. Rain and evapotranspiration for past days are a model's, so parts that add them up must let people correct the result.

Assistants read the weather with one tool, `weather`, which says the town. It has an access of its own, "Weather", since agreeing to notifications isn't agreeing to that. Finding a town, what Home Assistant offers, choosing a source, and seeing, saying or clearing where home is have none: they're an adult's, in Foyer.

## Revisit

When the Bureau offers a feed whose terms allow a household's program to read it, or when Foyer has several households (ADR-0014, stage 3): then a place each.
