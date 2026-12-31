# Other people's work in this repository

Foyer's own code is under [its licence](LICENSE). These parts are other people's, under theirs. The packages it's built with are listed in `Directory.Packages.props` and fetched when it's built.

| What | Where | Whose, and on what terms |
|---|---|---|
| SignalR's browser client | `src/Modules/Mise/assets/js/signalr.min.js`, `src/Modules/Feeding.Module/assets/signalr.min.js` | .NET Foundation and Contributors, [MIT](src/Foyer.Host/About/licences/MIT.txt) |
| htmx | `src/Foyer.Host/assets/js/htmx.min.js` | [htmx.org](https://htmx.org), Zero-Clause BSD |
| Google's API definitions | `proto/google` | Google LLC, [Apache License 2.0](src/Foyer.Host/About/licences/Apache-2.0.txt) |
| Atkinson Hyperlegible Next | `src/Foyer.Host/assets/fonts` | The Atkinson Hyperlegible Next Project Authors, SIL Open Font License 1.1 (beside each copy) |
| Towns | `src/Foyer.Host/Weather/towns.tsv` | [GeoNames](https://www.geonames.org), [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/); cut down and rounded |
| Weather, when it's asked for | not kept here | [Open-Meteo](https://open-meteo.com), [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) |
| Growing figures | `src/Modules/Potager/Data/Migrations` | facts only, each row naming its source. Some come from the State of Queensland ([CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)) and from Green Adelaide, Government of South Australia ([CC BY 3.0 AU](https://creativecommons.org/licenses/by/3.0/au/)) |
| Child growth standards | `src/Modules/Feeding.Core/Services/GrowthStandard.cs` | the World Health Organization's figures, by month as the CDC publishes them and by week from the WHO. Neither endorses Foyer |

The licences' texts are in `src/Foyer.Host/About/licences`, and Foyer shows them, with every library it uses, under **About Foyer**. SignalR is Copyright (c) .NET Foundation and Contributors, all rights reserved.
