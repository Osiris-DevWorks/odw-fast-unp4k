using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using unforge;

namespace sc.gamedata
{
	// Wikelo's contracts (his item-for-reward trades), for the RK website's
	// Warehouse: what each contract asks for, what it gives, and any
	// reputation it needs. Run with --wikelo <file>.
	//
	// CIG calls Wikelo "TheCollector". Every contract is a <Contract> inside
	// one ContractGenerator record. A contract's hand-ins are either an
	// override on the contract (HaulingOverride) or the hauling orders of the
	// ContractTemplate it points at; the override wins when both exist.
	// Records are looked up by GUID, not path: resource and tag records share
	// one path each, so a path lookup finds only the last of them.
	internal static class WikeloExtractor
	{
		public const String GeneratorPath = "libs/foundry/records/contracts/contractgenerator/thecollector.xml";

		public static WikeloOutput Extract(DataForge df, IDictionary<String, String> loc)
		{
			var root = df.ReadRecordByPathAsXml(GeneratorPath);
			var names = new NameCache(df, loc);
			var output = new WikeloOutput();

			foreach (var handler in Elements(root, ".//ContractGeneratorHandler_List"))
			{
				if (!Released(handler)) continue;
				var handlerName = XmlHelpers.Attr(handler, "debugName") ?? "";
				// Gates every contract of the handler shares (the intro tag, CrimeStat).
				var shared = handler.SelectSingleNode("defaultAvailability");

				foreach (var contract in Elements(handler, "contracts/Contract"))
				{
					if (!Released(contract)) continue;
					var template = names.Record(XmlHelpers.Attr(contract, "template"));
					if (template != null && !Released(template)) continue;

					var titleKey = XmlHelpers.Attr(
						contract.SelectSingleNode("paramOverrides/stringParamOverrides/ContractStringParam[@param='Title']"),
						"value");
					var title = NameResolver.Resolve(titleKey, loc, "");
					if (String.IsNullOrWhiteSpace(title)) continue; // untitled test contracts

					var orders = Orders(contract, template, names);
					if (orders.Count == 0) continue;

					var entry = new WikeloContract
					{
						id = XmlHelpers.Attr(contract, "id") ?? "",
						debug_name = XmlHelpers.Attr(contract, "debugName") ?? "",
						handler = handlerName,
						title = title.Trim(),
						orders = orders,
						reputation = Reputation(contract, shared, names),
					};
					Rewards(contract, names, entry);
					output.contracts.Add(entry);
				}
			}

			output.contracts = output.contracts
				.OrderBy(c => c.title, StringComparer.OrdinalIgnoreCase)
				.ToList();
			return output;
		}

		private static List<WikeloOrder> Orders(XmlElement contract, XmlElement? template, NameCache names)
		{
			var overrides = Elements(contract,
				".//MissionProperty[@missionVariableName='HaulingOverride']//haulingOrderContent/*").ToList();
			IEnumerable<XmlElement> source = overrides.Count > 0
				? overrides
				: template == null
					? Enumerable.Empty<XmlElement>()
					: Elements(template, ".//ObjectiveHandler_Hauling/haulingOrders/*");

			var orders = new List<WikeloOrder>();
			foreach (var o in source)
			{
				WikeloOrder? order = null;
				if (o.LocalName.EndsWith("_EntityClass", StringComparison.Ordinal))
				{
					var item = names.Entity(XmlHelpers.Attr(o, "entityClass"));
					if (item != null)
						order = new WikeloOrder
						{
							uuid = item.Uuid, class_name = item.ClassName, name = item.Name,
							amount = Math.Max(XmlHelpers.AttrInt(o, "minAmount"), 1), kind = "item",
						};
				}
				else if (o.LocalName.EndsWith("_Resource", StringComparison.Ordinal))
				{
					var res = names.Resource(XmlHelpers.Attr(o, "resource"));
					if (res != null)
						order = new WikeloOrder
						{
							uuid = res.Uuid, class_name = res.ClassName, name = res.Name,
							amount = Math.Max(XmlHelpers.AttrInt(o, "minSCU"), 1), kind = "resource",
						};
				}
				// HaulingOrder_Property is only the slot an override fills.
				if (order == null) continue;
				var same = orders.FirstOrDefault(x => x.uuid == order.uuid);
				if (same != null) same.amount += order.amount;
				else orders.Add(order);
			}
			return orders;
		}

		private static void Rewards(XmlElement contract, NameCache names, WikeloContract entry)
		{
			var results = contract.SelectSingleNode("contractResults/contractResults");
			if (results == null) return;
			foreach (var r in results.ChildNodes.OfType<XmlElement>())
			{
				switch (r.LocalName)
				{
					case "ContractResult_Item":
					{
						var item = names.Entity(XmlHelpers.Attr(r, "entityClass"));
						if (item != null) entry.rewards.Add(Reward(item, XmlHelpers.AttrInt(r, "amount", 1)));
						break;
					}
					case "ContractResult_ItemsWeighting":
					{
						var sets = Elements(r, ".//ItemAwardWeightings").ToList();
						var record = names.Record(XmlHelpers.Attr(r.SelectSingleNode(".//ItemAwardWeightingsParams"), "awardsRecord"));
						if (record != null) sets.AddRange(Elements(record, ".//ItemAwardWeightings"));
						var groups = sets
							.Select(set => Elements(set, ".//ItemAwardEntityClass")
								.Select(a => (item: names.Entity(XmlHelpers.Attr(a, "entityClass")), amount: XmlHelpers.AttrInt(a, "amountToAward", 1)))
								.Where(a => a.item != null)
								.Select(a => Reward(a.item!, a.amount))
								.ToList())
							.Where(g => g.Count > 0)
							.ToList();
						if (groups.Count == 1) entry.rewards.AddRange(groups[0]);
						else if (groups.Count > 1) entry.reward_choices.AddRange(groups);
						break;
					}
					case "BlueprintRewards":
						entry.blueprints = true;
						break;
					case "ContractResult_LegacyReputation":
					{
						var amount = names.Record(XmlHelpers.Attr(r.SelectSingleNode(".//contractResultReputationAmounts"), "reward"));
						var rep = XmlHelpers.AttrIntNullable(amount, "reputationAmount");
						if (rep != null) entry.reputation_reward = (entry.reputation_reward ?? 0) + rep.Value;
						break;
					}
				}
			}
		}

		private static WikeloReward Reward(Named item, Int32 amount)
			=> new() { uuid = item.Uuid, class_name = item.ClassName, name = item.Name, amount = Math.Max(amount, 1) };

		// The Wikelo standing a contract needs, by name ("Very Good Customer"),
		// or null when it needs none.
		private static String? Reputation(XmlElement contract, XmlNode? shared, NameCache names)
		{
			var gate = contract.SelectSingleNode("additionalPrerequisites/ContractPrerequisite_Reputation")
				?? shared?.SelectSingleNode(".//ContractPrerequisite_Reputation");
			if (gate == null) return null;
			var standing = names.Record(XmlHelpers.Attr(gate, "minStanding"));
			if (standing == null) return null;
			foreach (var attr in new[] { "displayName", "name" })
			{
				var key = XmlHelpers.Attr(standing, attr);
				if (String.IsNullOrEmpty(key)) continue;
				var name = key.StartsWith('@') ? NameResolver.Resolve(key, names.Loc, "") : key;
				if (!String.IsNullOrWhiteSpace(name)) return name.Trim();
			}
			return XmlHelpers.EntityIdFromRoot(standing);
		}

		private static Boolean Released(XmlNode node)
			=> XmlHelpers.Attr(node, "notForRelease") != "1" && XmlHelpers.Attr(node, "workInProgress") != "1";

		private static IEnumerable<XmlElement> Elements(XmlNode node, String xpath)
			=> node.SelectNodes(xpath)?.OfType<XmlElement>() ?? Enumerable.Empty<XmlElement>();

		internal sealed class Named
		{
			public String Uuid = "";
			public String ClassName = "";
			public String Name = "";
		}

		// Reads records by GUID once each and turns them into English names.
		private sealed class NameCache
		{
			private readonly DataForge _df;
			private readonly Dictionary<String, XmlElement?> _records = new(StringComparer.OrdinalIgnoreCase);
			private readonly Dictionary<String, Named?> _entities = new(StringComparer.OrdinalIgnoreCase);
			public readonly IDictionary<String, String> Loc;

			public NameCache(DataForge df, IDictionary<String, String> loc)
			{
				this._df = df;
				this.Loc = loc;
			}

			public XmlElement? Record(String? reference)
			{
				if (String.IsNullOrEmpty(reference) || !Guid.TryParse(reference, out var guid) || guid == Guid.Empty)
					return null;
				if (this._records.TryGetValue(reference, out var cached)) return cached;
				XmlElement? record = null;
				try
				{
					this._df.RecordStack.Clear();
					record = this._df.ReadRecordByReferenceAsXml(new XmlDocument(), guid);
				}
				catch (FileNotFoundException)
				{
				}
				this._records[reference] = record;
				return record;
			}

			// An item or vehicle: its class name and English name. Names come
			// straight from the loc key, without NameResolver's entity check,
			// which rejects valid keys such as Wikelo Favor's.
			public Named? Entity(String? reference)
			{
				if (String.IsNullOrEmpty(reference)) return null;
				if (this._entities.TryGetValue(reference, out var cached)) return cached;
				Named? named = null;
				var record = this.Record(reference);
				if (record != null)
				{
					var className = XmlHelpers.EntityIdFromRoot(record);
					var key = XmlHelpers.Attr(record.SelectSingleNode(".//AttachDef/Localization"), "Name")
						?? XmlHelpers.Attr(record.SelectSingleNode(".//VehicleComponentParams"), "vehicleName");
					named = new Named
					{
						Uuid = reference.ToLowerInvariant(),
						ClassName = className,
						Name = NameResolver.Resolve(key, this.Loc, className).Trim(),
					};
				}
				this._entities[reference] = named;
				return named;
			}

			public Named? Resource(String? reference)
			{
				var record = this.Record(reference);
				if (record == null) return null;
				var className = XmlHelpers.EntityIdFromRoot(record);
				return new Named
				{
					Uuid = reference!.ToLowerInvariant(),
					ClassName = className,
					Name = NameResolver.Resolve(XmlHelpers.Attr(record, "displayName"), this.Loc, className).Trim(),
				};
			}
		}
	}

	internal sealed class WikeloOutput
	{
		public Int32 schema_version { get; set; } = 1;
		public String generated_at { get; set; } = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
		public String? game_version { get; set; }
		public List<WikeloContract> contracts { get; set; } = new();
	}

	internal sealed class WikeloContract
	{
		public String id { get; set; } = "";
		public String debug_name { get; set; } = "";
		public String handler { get; set; } = "";
		public String title { get; set; } = "";
		/// <summary>Wikelo standing needed, e.g. "Very Good Customer"; null when none.</summary>
		public String? reputation { get; set; }
		public List<WikeloOrder> orders { get; set; } = new();
		/// <summary>Everything the contract gives.</summary>
		public List<WikeloReward> rewards { get; set; } = new();
		/// <summary>Alternative sets, one of which is given.</summary>
		public List<List<WikeloReward>> reward_choices { get; set; } = new();
		public Boolean blueprints { get; set; }
		public Int32? reputation_reward { get; set; }
	}

	internal sealed class WikeloOrder
	{
		public String uuid { get; set; } = "";
		public String class_name { get; set; } = "";
		public String name { get; set; } = "";
		public Int32 amount { get; set; }
		/// <summary>"item" (a count) or "resource" (SCU).</summary>
		public String kind { get; set; } = "item";
	}

	internal sealed class WikeloReward
	{
		public String uuid { get; set; } = "";
		public String class_name { get; set; } = "";
		public String name { get; set; } = "";
		public Int32 amount { get; set; }
	}
}
