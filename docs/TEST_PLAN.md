# Test plan

Amr runs this on the build artifacts the release PR's **Release** workflow uploads, before the release PR merges. Each feature pushed to the active `release/X.Y.Z` adds its own section of concrete pass/fail items under the release's heading; the sections are cleared after the release ships.

Every release also gets the standing checks:

- [ ] `unp4k` extracts a filtered set (for example `*.xml`) from a current LIVE `Data.p4k`, and a second run finds nothing new to extract.
- [ ] `unforge` converts `Game2.dcb` to XML, with and without an `--exclude` path.
- [ ] `unp4k.fs` mounts `Data.p4k` as a drive (Windows, Dokan installed) and opens a CryXML file as XML.
- [ ] The `linux-x64` build of `unp4k` (`dotnet unp4k.dll <Data.p4k> <filter>`) extracts one file.

## Next release

<!-- Add one section per feature, for example:
### #123: short name
- [ ] concrete step and what should happen
-->

### sc.gamedata --wikelo: Wikelo's contracts
- [ ] `sc.gamedata <Data.p4k> --wikelo wikelo_contracts.json --game-version <build>` writes the file and exits 0 without writing `game_data.json`.
- [ ] On 4.10.201.48085 it lists 71 contracts with 302 hand-ins, every contract titled, and no `notForRelease` or untitled test contract.
- [ ] "Now make Polaris. Short Time Deal." rewards the RSI Polaris Wikelo Special; "Most Special Wolf" needs Very Good Customer and "Special Idris For Killing" Very Best Customer.
- [ ] "Trade Merc Scrip for Favors?" asks for 50 MG Scrip and gives 1 Wikelo Favor; order names come from global.ini (no `@item_Name...` keys left).
- [ ] A normal run without `--wikelo` still writes `game_data.json` as before.

### unforge: a contract whose stops exclude each other no longer makes a 4.9 GB file
- [ ] On Star Citizen 5.0.0 (build 13468618), `unforge.cli.exe Game2.dcb` writes `libs/foundry/records/contracts/contractgenerator/interstellartransport_guild/ftl/ftl_careerboard.xml` at about 0.5 MB, where v4.0.4 writes 4.9 GB, and the whole run writes about 2 GB.
- [ ] That file lists 16 `<CareerContract>` entries, and `CB_ITG_R_FTL_Courier_Nyx_MultiPickupDelivery_Medium` has its eight stops (`PickupLocation_BP1` to `4`, `DropoffLocation_BP1` to `4`). A stop named in another stop's `<locations>` is written out, and the list inside that one holds names such as `<MissionProperty value="MissionProperty[5138]" />`.
- [ ] Every other record is the same as v4.0.4's, apart from the stack traces inside `Error reading array property` texts.
- [ ] With `--exclude-file` (Smart Citizen's list) the same record is written the same way.
