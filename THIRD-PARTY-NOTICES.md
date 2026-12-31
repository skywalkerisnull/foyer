# Other people's work in this repository

Foyer's own code is under [its licence](LICENSE). These parts are other people's, under theirs. The packages it's built with are listed in `Directory.Packages.props` and fetched when it's built.

| What | Where | Whose, and on what terms |
|---|---|---|
| SignalR's browser client | `src/Modules/Mise/assets/js/signalr.min.js`, `src/Modules/Feeding.Module/assets/signalr.min.js` | .NET Foundation and Contributors, MIT (below) |
| htmx | `src/Foyer.Host/assets/js/htmx.min.js` | [htmx.org](https://htmx.org), Zero-Clause BSD |
| Google's API definitions | `proto/google` | Google LLC, [Apache License 2.0](docs/licences/Apache-2.0.txt) |
| Atkinson Hyperlegible | beside each copy of the font | Braille Institute of America, SIL Open Font License (beside each copy) |
| Towns | `src/Foyer.Host/Weather/towns.tsv` | [GeoNames](https://www.geonames.org), [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/); cut down and rounded |
| Weather, when it's asked for | not kept here | [Open-Meteo](https://open-meteo.com), [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) |
| Growing figures | `src/Modules/Potager/Data/Migrations` | facts only, each row naming its source. Some come from the State of Queensland ([CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)) and from Green Adelaide, Government of South Australia ([CC BY 3.0 AU](https://creativecommons.org/licenses/by/3.0/au/)) |
| Child growth standards | `src/Modules/Feeding.Core/Services/GrowthStandard.cs` | the World Health Organization's figures, by month as the CDC publishes them and by week from the WHO. Neither endorses Foyer |

## MIT, for SignalR

Copyright (c) .NET Foundation and Contributors. All rights reserved.

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
