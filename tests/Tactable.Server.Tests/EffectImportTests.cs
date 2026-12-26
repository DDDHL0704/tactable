using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Tactable.Server.Tests;

public sealed class EffectImportTests(TactableApp app) : IClassFixture<TactableApp>
{
    public static TheoryData<string, string> Operations => new()
    {
        { """{"type":"damage","amount":1}""", """{"type":"damage","amount":-1}""" },
        { """{"type":"strain","amount":0}""", """{"type":"strain","amount":true}""" },
        { """{"type":"recover","amount":2,"resource":"both"}""", """{"type":"recover","amount":2,"resource":"points"}""" },
        { """{"type":"applyCondition","conditionId":"stalled","duration":{"type":"round","amount":1}}""",
            """{"type":"applyCondition","conditionId":"stalled","duration":{"type":"round","amount":0}}""" },
        { """{"type":"removeCondition","conditionId":"stalled"}""", """{"type":"removeCondition","conditionId":"missing"}""" },
        { """{"type":"defeat","target":{"kind":"enemy"}}""", """{"type":"defeat","target":"enemy"}""" },
        { """{"type":"addDie","pool":"attack","die":"strike","count":1}""",
            """{"type":"addDie","pool":"attack","die":"unknown","count":1}""" },
        { """{"type":"removeDie","pool":"defense","count":1}""", """{"type":"removeDie","pool":"defense","count":0}""" },
        { """{"type":"rerollDie","pool":"attackOrDefense","count":1,"choose":"required"}""",
            """{"type":"rerollDie","pool":"attackOrDefense","count":1}""" },
        { """{"type":"rerollDie","pool":"test","count":1,"selector":"first"}""",
            """{"type":"rerollDie","pool":"test","count":1,"selector":[]}""" },
        { """{"type":"modifyRoll","field":"damage","delta":-1,"roll":"current"}""",
            """{"type":"modifyRoll","field":"speed","delta":1,"roll":"current"}""" },
        { """{"type":"modifyRoll","field":"successes","delta":1,"roll":"current"}""",
            """{"type":"modifyRoll","field":"speed","delta":1,"roll":"current"}""" },
        { """{"type":"pierce","amount":2,"roll":"current"}""", """{"type":"pierce","amount":2}""" },
        { """{"type":"replaceDie","pool":"attack","from":"strike","to":["aim","strike"]}""",
            """{"type":"replaceDie","pool":"attack","from":"strike","to":[]}""" },
        { """{"type":"blast","radius":1,"amount":2}""", """{"type":"blast","radius":0,"amount":2}""" },
        { """{"type":"cleave","amount":{"ref":"roll.damage"}}""", """{"type":"cleave","amount":{"ref":5}}""" },
        { """{"type":"move","destination":[{"x":0,"y":255}],"points":0}""",
            """{"type":"move","destination":[{"x":0,"y":256}]}""" },
        { """{"type":"move","destination":{"kind":"playerChoice","objectKind":"space","range":2},"mode":"push","points":1}""",
            """{"type":"move","destination":{"kind":"playerChoice","objectKind":"figure"},"points":1}""" },
        { """{"type":"move","destination":{"x":0,"y":1},"mode":"voluntary"}""",
            """{"type":"move","destination":{"x":0,"y":1},"mode":"teleport"}""" },
        { """{"type":"move","destination":{"x":0,"y":1},"onMoved":[{"type":"openAdjacentUnlockedDoor","target":{"kind":"self"}}]}""",
            """{"type":"move","destination":{"x":0,"y":1},"onMoved":[{"type":"openAdjacentUnlockedDoor","target":3}]}""" },
        { """{"type":"move","mode":"voluntarySpaces","destination":{"kind":"playerChoice","objectKind":"space"}}""",
            """{"type":"move","mode":"voluntarySpaces","destination":{"kind":"playerChoice","objectKind":"token"}}""" },
        { """{"type":"move","mode":"voluntarySpaces","mobileTransit":true,"destination":{"kind":"playerChoice","objectKind":"space"}}""",
            """{"type":"move","mode":"push","mobileTransit":true,"destination":{"kind":"playerChoice","objectKind":"space"}}""" },
        { """{"type":"move","mode":"voluntarySpaces","mobileTransit":true,"destination":{"kind":"playerChoice","objectKind":"space"}}""",
            """{"type":"move","mode":"voluntarySpaces","mobileTransit":true,"destination":{"x":1,"y":0}}""" },
        { """{"type":"move","mode":"voluntarySpaces","choosePath":true,"destination":{"kind":"playerChoice","objectKind":"space"}}""",
            """{"type":"move","mode":"exactSpaces","points":2,"choosePath":true,"destination":{"kind":"playerChoice","objectKind":"space"}}""" },
        { """{"type":"move","mode":"voluntarySpaces","choosePath":true,"destination":{"kind":"playerChoice","objectKind":"space"}}""",
            """{"type":"move","mode":"voluntarySpaces","choosePath":true,"allowStay":true,"destination":{"kind":"playerChoice","objectKind":"space"}}""" },
        { """{"type":"move","mode":"exactSpaces","points":2,"destination":{"kind":"playerChoice","objectKind":"space"}}""",
            """{"type":"move","mode":"exactSpaces","points":0,"destination":{"kind":"playerChoice","objectKind":"space"}}""" },
        { """{"type":"move","mode":"exactSpaces","points":2,"destination":{"kind":"playerChoice","objectKind":"space"}}""",
            """{"type":"move","mode":"exactSpaces","points":2,"destination":{"x":1,"y":0}}""" },
        { """{"type":"insertAction","actionKind":"attack","weapon":"melee"}""",
            """{"type":"insertAction","actionKind":"attack","weapon":"melee","attack":{"type":"ranged","dice":["aim"]}}""" },
        { """{"type":"place","target":{"kind":"self"},"destination":{"kind":"playerChoice","objectKind":"space","range":2}}""",
            """{"type":"place","target":{"kind":"self"},"destination":{"kind":"playerChoice","objectKind":"figure"}}""" },
        { """{"type":"placeToken","tokenDefId":"crate","destination":{"kind":"playerChoice","objectKind":"space"},"count":2,"optional":true,"health":{"ref":"threat-level"}}""",
            """{"type":"placeToken","tokenDefId":"missing","destination":{"kind":"playerChoice","objectKind":"space"}}""" },
        { """{"type":"placeToken","tokenDefId":"crate","destination":{"kind":"playerChoice","objectKind":"space"}}""",
            """{"type":"placeToken","tokenDefId":"crate","destination":{"kind":"playerChoice","objectKind":"figure"}}""" },
        { """{"type":"placeToken","tokenDefId":"crate","source":{"kind":"playerChoice","objectKind":"token"},"destination":{"kind":"adjacent","objectKind":"space"},"allowOccupied":false}""",
            """{"type":"placeToken","tokenDefId":"crate","source":{"kind":"playerChoice","objectKind":"figure"},"destination":{"kind":"adjacent","objectKind":"space"}}""" },
        { """{"type":"placeToken","tokenDefId":"crate","source":{"kind":"playerChoice","objectKind":"token"},"destination":{"kind":"adjacent","objectKind":"space"}}""",
            """{"type":"placeToken","tokenDefId":"crate","source":{"kind":"playerChoice","objectKind":"token"},"destination":{"kind":"adjacent","objectKind":"space","anchor":"source.figure"}}""" },
        { """{"type":"extraMovement","points":2}""", """{"type":"extraMovement","points":0}""" },
        { """{"type":"extraMovement","points":2,"immediateOutsideActivation":true}""",
            """{"type":"extraMovement","points":2,"immediateOutsideActivation":"true"}""" },
        { """{"type":"extraAttack","attacker":{"kind":"self"},"perAttackDie":true,"attack":{"type":"melee","dice":["strike"]}}""",
            """{"type":"extraAttack","attacker":{"kind":"self"},"perAttackDie":true}""" },
        { """{"type":"extraAttack","attacker":{"kind":"self"},"perAttackDie":false}""",
            """{"type":"extraAttack","attacker":{"kind":"ally"},"perAttackDie":true,"attack":{"type":"melee","dice":["strike"]}}""" },
        { """{"type":"extraAttack","attacker":{"kind":"self"},"target":{"kind":"enemy"}}""",
            """{"type":"extraAttack","attacker":{"kind":"self"},"target":{"kind":"range"}}""" },
        { """{"type":"insertAction","actionKind":"attack","attackModifiers":{"accuracy":3,"pierce":2,"suppressAbilities":true}}""",
            """{"type":"insertAction","actionKind":"move","attackModifiers":{"accuracy":3}}""" },
        { """{"type":"extraAttack","attacker":{"kind":"self"},"attackModifiers":{"suppressAbilities":false}}""",
            """{"type":"extraAttack","attacker":{"kind":"self"},"attackModifiers":{"suppressAbilities":"true"}}""" },
        { """{"type":"insertAction","actionKind":"attack","attackModifiers":{"defenseDice":["guard"]}}""",
            """{"type":"insertAction","actionKind":"attack","attackModifiers":{"defenseDice":["strike"]}}""" },
        { """{"type":"insertAction","actionKind":"attack","attackModifiers":{"blast":1}}""",
            """{"type":"insertAction","actionKind":"attack","attackModifiers":{"blast":-1}}""" },
        { """{"type":"extraAttack","attacker":{"kind":"self"},"attackModifiers":{"blast":1}}""",
            """{"type":"extraAttack","attacker":{"kind":"self"},"attackModifiers":{"blast":1.5}}""" },
        { """{"type":"extraAttack","attacker":{"kind":"self"},"attackModifiers":{"pierce":3}}""",
            """{"type":"extraAttack","attacker":{"kind":"self"},"attackModifiers":{"pierce":-1}}""" },
        { """{"type":"extraAttack","attacker":{"kind":"self"},"attackModifiers":{"removeAttackDie":true}}""",
            """{"type":"extraAttack","attacker":{"kind":"self"},"attackModifiers":{"removeAttackDie":"true"}}""" },
        { """{"type":"extraAttack","attacker":{"kind":"self"},"attackModifiers":{"defenseDice":["guard"]}}""",
            """{"type":"extraAttack","attacker":{"kind":"self"},"attackModifiers":{"defenseDice":["strike"]}}""" },
        { """{"type":"extraAttack","attacker":{"kind":"self"},"attackModifiers":{"attackDice":["aim"],"damage":-1,"surges":[{"cost":1,"damage":1,"textZh":"占位涌动"}]}}""",
            """{"type":"extraAttack","attacker":{"kind":"self"},"attackModifiers":{"attackDice":["guard"]}}""" },
        { """{"type":"extraAction","actionKind":"rest"}""", """{"type":"extraAction","actionKind":true}""" },
        { """{"type":"choose","choiceId":"pick","source":["left","right"],"required":true,"prompt":"选一个"}""",
            """{"type":"choose","choiceId":"pick","source":["left","right"],"required":1,"prompt":"选一个"}""" },
        { """{"type":"choose","choiceId":"pick","source":["left","right"],"required":true,"remember":"round","prompt":"选一个"}""",
            """{"type":"choose","choiceId":"pick","source":["left","right"],"required":true,"remember":"mission","prompt":"选一个"}""" },
        { """{"type":"consumeChoice","choiceId":"pick"}""",
            """{"type":"consumeChoice"}""" },
        { """{"type":"if","condition":{"type":"round","round":1},"then":[{"type":"damage","amount":1}]}""",
            """{"type":"if","condition":{"type":"round","round":1},"then":[{"type":"damage","amount":-1}]}""" },
        { """{"type":"sequence","operations":[{"type":"defeat"}]}""", """{"type":"sequence","operations":[]}""" },
        { """{"type":"markOnce","key":"done","scope":"round","limit":1}""",
            """{"type":"markOnce","key":"done","scope":"round","limit":0}""" },
        { """{"type":"markOnce","key":"done","scope":"round","per":"group","limit":1}""",
            """{"type":"markOnce","key":"done","scope":"round","per":"deployment","limit":1}""" },
        { """{"type":"markOnce","key":"done","scope":"attack","per":"shared","limit":1}""",
            """{"type":"markOnce","key":"done","scope":"attack","per":"shared","limit":0}""" },
        { """{"type":"exhaust","card":"self"}""", """{"type":"exhaust","card":""}""" },
        { """{"type":"discard","card":"self","destination":"supply"}""",
            """{"type":"discard","card":"self","destination":false}""" },
        { """{"type":"card.move","card":"card.id","destination":"source.cardZone"}""",
            """{"type":"card.move","card":"card.id"}""" },
        { """{"type":"draw","deck":"supply","count":1,"visibility":"owner"}""",
            """{"type":"draw","deck":"supply","count":1,"visibility":"p3"}""" },
        { """{"type":"reveal","object":"self","visibility":"all"}""", """{"type":"reveal","object":"self"}""" },
        { """{"type":"resource","resourceId":"supply","delta":-2,"target":"p2"}""",
            """{"type":"resource","resourceId":"supply","delta":1.5,"target":"p2"}""" },
        { """{"type":"roll","dice":["strike"],"storeAs":"result"}""", """{"type":"roll","dice":true,"storeAs":"result"}""" },
        { """{"type":"test","attribute":"strength","difficulty":2,"onFailure":[{"type":"strain","amount":1}]}""",
            """{"type":"test","attribute":"strength","onFailure":[{"type":"strain","amount":1}]}""" },
        { """{"type":"test","attribute":"strength","difficulty":2,"storeAs":"successes"}""",
            """{"type":"test","attribute":"strength","difficulty":2,"storeAs":false}""" },
        { """{"type":"test","attribute":"strength","difficulty":2,"strainBonus":{"cost":2,"successes":1}}""",
            """{"type":"test","attribute":"strength","difficulty":2,"strainBonus":{"cost":0,"successes":1}}""" },
        { """{"type":"test","attribute":"strength","difficulty":1,"successModifier":-1}""",
            """{"type":"test","attribute":"strength","difficulty":1,"successModifier":"-1"}""" },
        { """{"type":"test","attribute":"strength","difficulty":2,"strainBonus":{"maxCost":2,"successesPerCost":1}}""",
            """{"type":"test","attribute":"strength","difficulty":2,"strainBonus":{"maxCost":2,"successesPerCost":0}}""" },
        { """{"type":"test","attribute":"strength","difficulty":2,"strainBonus":{"cost":2,"successes":1}}""",
            """{"type":"test","attribute":"strength","difficulty":2,"strainBonus":{"cost":2,"successes":1,"maxCost":2}}""" },
        { """{"type":"modifyCost","costKind":"supply","delta":-2,"limit":3}""",
            """{"type":"modifyCost","costKind":"supply","delta":-2,"limit":-3}""" }
    };

    public static TheoryData<string, string, string> ExtendedOperations => new()
    {
        { "activation.end", """{"type":"distributePowerMarkers","amount":2,"powerByDefenseDie":{"guard":"power.block"},"target":{"kind":"playerChoice","objectKind":"figure"}}""",
            """{"type":"distributePowerMarkers","amount":2,"powerByDefenseDie":{"strike":"power.block"},"target":{"kind":"playerChoice","objectKind":"figure"}}""" },
        { "activation.beforeStart", """{"type":"distributePowerMarkers","amount":{"ref":"heroActivationsUsed.p2"},"target":{"kind":"playerChoice","objectKind":"figure","sameGroupAs":"activation.groupId"}}""",
            """{"type":"distributePowerMarkers","amount":-1,"target":{"kind":"playerChoice","objectKind":"figure"}}""" },
        { "figure.defeated", """{"type":"insertAction","target":{"kind":"self"},"actionKind":"attack","attackFrom":"defeat.figure"}""",
            """{"type":"insertAction","target":{"kind":"self"},"actionKind":"attack","attackFrom":"defeat.figure","attack":{"type":"ranged","dice":["aim"]}}""" },
        { "mission.start", """{"type":"modifyStat","stat":"health","delta":2,"duration":{"type":"task"}}""",
            """{"type":"modifyStat","stat":"health","delta":2,"duration":{"type":"task","amount":2}}""" },
        { "mission.start", """{"type":"modifyStat","stat":"powerLimit","delta":1,"duration":{"type":"task"}}""",
            """{"type":"modifyStat","stat":"powerLimit","delta":1,"duration":{"type":"round"}}""" },
        { "mission.start", """{"type":"modifyThreatLevel","delta":2,"duration":{"type":"round"}}""",
            """{"type":"modifyThreatLevel","delta":2,"duration":{"type":"activation"}}""" },
        { "figure.beforeDefeat", """{"type":"replaceDefeat","operations":[{"type":"recover","resource":"damage","amount":1}]}""",
            """{"type":"replaceDefeat","operations":[{"type":"replaceDefeat","operations":[{"type":"damage","amount":1}]}]}""" },
        { "attack.resolve", """{"type":"forEachTarget","target":{"kind":"adjacent","anchor":"attack.target"},"limit":8,"operations":[{"type":"damage","amount":1}]}""",
            """{"type":"forEachTarget","limit":257,"operations":[{"type":"damage","amount":1}]}""" },
        { "attack.dicePool", """{"type":"removeDie","pool":"defense","count":1,"choose":"required"}""",
            """{"type":"removeDie","pool":"test","count":1,"choose":"required"}""" },
        { "attack.beforePowerMarker", """{"type":"allowPowerMarker","markerIds":["power.block","power.evade"],"target":{"kind":"ally"}}""",
            """{"type":"allowPowerMarker","markerIds":["charge"],"target":{"kind":"ally"}}""" },
        { "attack.beforePowerMarker", """{"type":"convertPowerMarker","markerId":"power.surge","as":"power.damage"}""",
            """{"type":"convertPowerMarker","markerId":"power.surge","as":"power.surge"}""" },
        { "attack.powerMarker", """{"type":"removeDie","pool":"defense","count":1,"choose":"required"}""",
            """{"type":"removeDie","pool":"attack","count":1,"choose":"required"}""" },
        { "attack.roll", """{"type":"rerollDie","pool":"attack","count":1,"attackIcons":1}""",
            """{"type":"rerollDie","pool":"defense","count":1,"attackIcons":1}""" },
        { "attack.roll", """{"type":"rerollDie","pool":"defense","count":1,"recordFlag":"guard"}""",
            """{"type":"rerollDie","pool":"defense","count":1,"recordFlag":true}""" },
        { "test.roll", """{"type":"rerollDie","pool":"test","count":1}""",
            """{"type":"rerollDie","pool":"test","count":1,"recordFlag":"guard"}""" },
        { "attack.beforeSurges", """{"type":"addBlast","amount":1}""",
            """{"type":"addBlast","amount":0}""" },
        { "attack.beforeSurges", """{"type":"addCleave","amount":1}""",
            """{"type":"addCleave","amount":-1}""" },
        { "attack.beforeSurges", """{"type":"chooseDieFace","pool":"attack","attackIcons":1,"choose":"optional"}""",
            """{"type":"chooseDieFace","pool":"attack","attackIcons":-1}""" },
        { "attack.roll", """{"type":"convertRoll","pool":"attack","from":"damage","to":"surge","count":1}""",
            """{"type":"convertRoll","pool":"test","from":"damage","to":"surge","count":1}""" },
        { "attack.roll", """{"type":"convertRoll","pool":"defense","from":"evade","to":["block","evade"],"count":1}""",
            """{"type":"convertRoll","pool":"defense","from":"evade","to":"evade","count":1}""" },
        { "defense.resolve", """{"type":"convertRoll","pool":"defense","from":"dodge","to":"evade","count":2}""",
            """{"type":"convertRoll","pool":"defense","from":"dodge","to":"dodge","count":2}""" },
        { "attack.resolve", """{"type":"convertRoll","pool":"defense","from":"evade","to":"block","count":1}""",
            """{"type":"convertRoll","pool":"defense","from":"evade","to":"block","count":0}""" },
        { "attack.resolve", """{"type":"spendMarker","markerId":"charge","target":{"kind":"self"},"storeAs":"paid"}""",
            """{"type":"spendMarker","markerId":"charge","target":{"kind":"self"}}""" },
        { "attack.resolve", """{"type":"spendMarker","markerId":"charge","card":"source.card","storeAs":"paid"}""",
            """{"type":"spendMarker","markerId":"charge","card":"source.card","target":{"kind":"self"},"storeAs":"paid"}""" },
        { "defense.resolve", """{"type":"spendMarkerForRoll","markerId":"charge","figure":"attack.target","fields":["block","evade"]}""",
            """{"type":"spendMarkerForRoll","markerId":"charge","figure":"attack.target","fields":["block","block"]}""" },
        { "attack.beforeSurges", """{"type":"spendMarkerForRoll","markerId":"charge","figure":"attack.target","fields":["evade"]}""",
            """{"type":"spendMarkerForRoll","markerId":"charge","figure":"attack.target","fields":["dodge"]}""" },
        { "attack.resolve", """{"type":"spendMarkerForRoll","markerId":"charge","figure":"attack.attacker","fields":["damage"]}""",
            """{"type":"spendMarkerForRoll","markerId":"charge","figure":"attack.attacker","fields":["surge"]}""" },
        { "attack.after", """{"type":"modifyRoll","roll":"current","field":"damage","delta":1}""",
            """{"type":"spendMarkerForRoll","markerId":"charge","figure":"attack.attacker","fields":["damage"]}""" },
        { "attack.damage", """{"type":"replaceDamage","resource":"zero"}""",
            """{"type":"replaceDamage","resource":"health"}""" },
        { "defense.resolve", """{"type":"reducePierce","amount":1}""",
            """{"type":"reducePierce","amount":0}""" },
        { "attack.resolve", """{"type":"reducePierce","convertTo":"damage"}""",
            """{"type":"reducePierce","convertTo":"surge"}""" },
        { "attack.resolve", """{"type":"requireAttackAccuracy","amount":1}""",
            """{"type":"requireAttackAccuracy","amount":0}""" },
        { "attack.damage", """{"type":"replaceDamage","resource":"zero"}""",
            """{"type":"reducePierce","amount":1}""" },
        { "attack.damage", """{"type":"replaceDamage","resource":"strain"}""",
            """{"type":"replaceDamage"}""" },
        { "attack.beforeDeclare", """{"type":"addSurge","ability":{"cost":1,"damage":1,"maxUses":2}}""",
            """{"type":"addSurge","ability":{"cost":1,"damage":1,"maxUses":0}}""" },
        { "attack.beforeDeclare", """{"type":"modifySurgeUses","amount":1}""",
            """{"type":"modifySurgeUses","amount":0}""" },
        { "rest.after", """{"type":"returnCard","card":"source.card","position":"top"}""",
            """{"type":"returnCard","card":"source.card","position":"discard"}""" },
        { "effect.activate", """{"type":"deploy","groupRef":"guard","regionId":"depot"}""",
            """{"type":"deploy","groupRef":"guard","regionId":1}""" },
        { "attack.surgeSpend", """{"type":"deployWithSurge","groupRef":"guard","costKind":"deploy"}""",
            """{"type":"deployWithSurge","groupRef":"guard","costKind":"supply"}""" },
        { "interact.after", """{"type":"returnGroup","groupRef":"guard"}""",
            """{"type":"returnGroup","groupRef":""}""" },
        { "effect.activate", """{"type":"resolveAbility","effectId":"practice-linked","times":2,"range":1}""",
            """{"type":"resolveAbility","effectId":"missing"}""" },
        { "effect.activate", """{"type":"resolveAbility","effectId":"practice-linked","perActivation":2}""",
            """{"type":"resolveAbility","effectId":"practice-linked","perActivation":0}""" },
        { "round.end", """{"type":"extraActivation","action":"transfer","from":{"kind":"self"},"target":{"kind":"ally"}}""",
            """{"type":"extraActivation","action":"transfer","target":{"kind":"ally"}}""" },
        { "campaign.settle", """{"type":"missionRoute","storybookId":"depot","next":"choose","forced":["reinforce"]}""",
            """{"type":"missionRoute","storybookId":"depot","forced":["crate-run"]}""" }
    };

    [Theory]
    [MemberData(nameof(ExtendedOperations))]
    public async Task ImportValidatesSecondBatchOperations(string timing, string legal, string illegal)
    {
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["id"] = "extended-effect-demo";
        package["cards"]![0]!["name"] = "补给箱";
        package["storybooks"]![0]!["missions"]!.AsArray().Add(JsonNode.Parse(
            """{"id":"reinforce","scenarioId":"supplies","kind":"forced"}"""));
        var valid = Effect("card", "p1-card-01", legal);
        valid["timing"] = new JsonArray(timing);
        if (timing == "figure.beforeDefeat")
            valid["mode"] = "replacement";
        package["effects"] = new JsonArray(valid);
        if (legal.Contains("resolveAbility", StringComparison.Ordinal))
        {
            var linked = legal.Contains("perActivation", StringComparison.Ordinal)
                ? Effect("unit", (string)package["units"]![0]!["id"]!, """{"type":"damage","amount":1}""")
                : Effect("card", "p1-card-01", """{"type":"damage","amount":1}""");
            linked["id"] = "practice-linked";
            linked["timing"] = new JsonArray("effect.activate");
            package["effects"]!.AsArray().Add(linked);
        }
        using var success = await StoryDataTests.Import(http, package);
        Assert.True(success.IsSuccessStatusCode, await success.Content.ReadAsStringAsync());

        valid["operations"] = new JsonArray(JsonNode.Parse(illegal));
        Assert.Contains("卡牌「补给箱（p1-card-01）」第 1 条效果", await Error(http, package));

        if (timing is "figure.beforeDefeat" or "figure.defeated" or "campaign.settle")
        {
            valid["operations"] = new JsonArray(JsonNode.Parse(legal));
            valid["timing"] = new JsonArray(timing, "attack.after");
            Assert.Contains("只能用于", await Error(http, package));
        }
        if (timing == "attack.beforeSurges" && legal.Contains("chooseDieFace", StringComparison.Ordinal))
        {
            valid["operations"] = new JsonArray(JsonNode.Parse(legal));
            valid["timing"] = new JsonArray("attack.roll", "attack.after");
            Assert.Contains("骰面选择需要 attack.roll 或 attack.beforeSurges 时点", await Error(http, package));
        }
        if (timing == "attack.dicePool")
        {
            valid["operations"] = new JsonArray(JsonNode.Parse(legal));
            valid["timing"] = new JsonArray("attack.roll");
            Assert.Contains("需要 attack.dicePool 时点", await Error(http, package));
        }
        if (timing == "attack.beforePowerMarker")
        {
            valid["operations"] = new JsonArray(JsonNode.Parse(legal));
            valid["timing"] = new JsonArray("attack.powerMarker");
            Assert.Contains("需要 attack.beforePowerMarker 时点", await Error(http, package));
        }
        if (timing == "attack.damage")
        {
            valid["operations"] = new JsonArray(JsonNode.Parse(legal));
            valid["timing"] = new JsonArray("attack.resolve");
            Assert.Contains("需要 attack.damage 时点", await Error(http, package));
        }
        if (legal.Contains("\"type\":\"convertRoll\"") && timing == "attack.roll" || legal.Contains("\"type\":\"modifySurgeUses\""))
        {
            valid["operations"] = new JsonArray(JsonNode.Parse(legal));
            valid["timing"] = new JsonArray("attack.surgeResolve");
            Assert.Contains(timing == "attack.roll" ? "图标转换需要" : "涌动次数修正需要",
                await Error(http, package));
        }
    }

    [Theory]
    [InlineData("borrowCommand")]
    [InlineData("searchCommandByFigureName")]
    public async Task CommandSearchOrLoanRequiresUserAndAction(string operation)
    {
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var card = package["cards"]!.AsArray().Single(c => (string?)c!["id"] == "p1-card-01")!;
        var effect = Effect("card", "p1-card-01", $$"""{"type":"{{operation}}"}""");
        effect["timing"] = new JsonArray("card.commandPlay");
        package["effects"] = new JsonArray(effect);
        Assert.Contains("需要指定使用者", await Error(http, package));
        card["commandUser"] = new JsonObject { ["anyFigure"] = true };
        Assert.Contains("需要指定使用者", await Error(http, package));
    }

    [Fact]
    public async Task RemoveOpponentCommandDiscardRequiresCommandSourceAndPlayWindow()
    {
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var effect = Effect("card", "p1-card-01", """{"type":"removeOpponentCommandDiscard"}""");
        package["effects"] = new JsonArray(effect);
        Assert.Contains("移除对手指令弃牌", await Error(http, package));
        effect["timing"] = new JsonArray("card.commandPlay");
        var card = package["cards"]!.AsArray().Single(c => (string?)c!["id"] == "p1-card-01")!;
        card["deck"] = "普通";
        Assert.Contains("移除对手指令弃牌", await Error(http, package));
    }

    [Fact]
    public async Task CommandActionOptionsRequireDistinctLabelsAndAnActiveUser()
    {
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var card = package["cards"]!.AsArray().Single(c => (string?)c!["id"] == "p1-card-01")!;
        var effect = Effect("card", "p1-card-01", """{"type":"extraMovement","points":1}""");
        effect["timing"] = new JsonArray("card.commandPlay");
        effect["cost"] = JsonNode.Parse("""{"type":"action","amount":1,"actionOptions":["甲","乙"]}""");
        package["effects"] = new JsonArray(effect);
        Assert.Contains("actionOptions", await Error(http, package));
        card["commandUser"] = new JsonObject { ["anyFigure"] = true, ["duringActivation"] = true };
        effect["cost"]!["actionOptions"] = new JsonArray("甲", "甲");
        Assert.Contains("actionOptions", await Error(http, package));
        effect["cost"]!["actionOptions"] = new JsonArray("甲", "乙");
        effect["cost"]!["amount"] = 2;
        Assert.Contains("actionOptions", await Error(http, package));
    }

    [Fact]
    public async Task CompletedAbilityCommandNeedsUserAndCompletionWindow()
    {
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var card = package["cards"]!.AsArray().Single(c => (string?)c!["id"] == "p1-card-01")!;
        var effect = Effect("card", "p1-card-01", """{"type":"drawCommands","count":1}""");
        effect["source"]!["commandResponse"] = "effectUser";
        effect["timing"] = new JsonArray("effect.after");
        package["effects"] = new JsonArray(effect);
        Assert.Contains("commandResponse", await Error(http, package));
        card["commandUser"] = new JsonObject { ["anyFigure"] = true };
        effect["timing"] = new JsonArray("attack.after");
        Assert.Contains("commandResponse", await Error(http, package));
    }

    [Fact]
    public async Task CommandExchangeRequiresActualPaymentAndMatchingWindow()
    {
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var card = package["cards"]!.AsArray().Single(c => (string?)c!["id"] == "p1-card-01")!;
        var effect = Effect("card", "p1-card-01", """{"type":"returnExchangePayment"}""");
        effect["timing"] = new JsonArray("effect.after");
        package["effects"] = new JsonArray(effect);
        Assert.Contains("双方弃牌响应", await Error(http, package));
        effect["source"]!["commandResponse"] = "exchange";
        Assert.Contains("commandResponse", await Error(http, package));
        card["commandUser"] = new JsonObject { ["anyFigure"] = true };
        effect["timing"] = new JsonArray("activation.start");
        Assert.Contains("commandResponse", await Error(http, package));
        effect["completion"] = new JsonObject { ["targetRef"] = "exchange.payment" };
        Assert.Contains("支付实例", await Error(http, package));
    }

    [Fact]
    public async Task MoverCommandRequiresMassiveUserAndDisplacementWindow()
    {
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var card = package["cards"]!.AsArray().Single(c => (string?)c!["id"] == "p1-card-01")!;
        var response = Effect("card", "p1-card-01", """{"type":"damage","amount":1}""");
        response["source"]!["commandResponse"] = "mover";
        response["timing"] = new JsonArray("figure.beforeDisplacement");
        package["effects"] = new JsonArray(response);
        card["commandUser"] = new JsonObject { ["anyFigure"] = true };
        Assert.Contains("commandResponse", await Error(http, package));
        card["commandUser"] = new JsonObject { ["massive"] = true };
        response["timing"] = new JsonArray("figure.enterSpace");
        Assert.Contains("commandResponse", await Error(http, package));
    }

    [Fact]
    public async Task GroupExchangeRequiresResponseAndNonemptyTags()
    {
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var response = Effect("card", "p1-card-01", """{"type":"exchangeGroupReadiness","sharedTags":[]}""");
        response.Remove("target");
        response["timing"] = new JsonArray("activation.groupEnd");
        package["effects"] = new JsonArray(response);
        Assert.Contains("整组激活结束响应", await Error(http, package));
        response["source"]!["commandResponse"] = "groupEnd";
        Assert.Contains("sharedTags", await Error(http, package));
        response["operations"]![0]!["sharedTags"] = new JsonArray(" ");
        Assert.Contains("sharedTags", await Error(http, package));
    }

    [Fact]
    public async Task GroupEndCommandRequiresGroupTimingAndValidCombinedCost()
    {
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var response = Effect("card", "p1-card-01", """
            {"type":"insertGroupActivation","target":{"kind":"playerChoice","objectKind":"deploymentGroup"},
             "maxCombinedCost":-1,"samePrintedName":true}
            """);
        response.Remove("target");
        response["source"]!["commandResponse"] = "groupEnd";
        package["effects"] = new JsonArray(response);
        Assert.Contains("commandResponse", await Error(http, package));
        response["timing"] = new JsonArray("activation.groupEnd");
        Assert.Contains("maxCombinedCost", await Error(http, package));
        response["operations"]![0]!["maxCombinedCost"] = 8;
        response["source"]!.AsObject().Remove("commandResponse");
        response["timing"] = new JsonArray("round.start");
        Assert.Contains("仅用于整组激活结束", await Error(http, package));
    }

    [Fact]
    public async Task RepeatSpecialRequiresAnActivationStartResponse()
    {
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var card = package["cards"]!.AsArray().Single(c => (string?)c!["id"] == "p1-card-01")!;
        card["commandUser"] = new JsonObject { ["anyFigure"] = true };
        var response = Effect("card", "p1-card-01", """{"type":"allowRepeatSpecialAction"}""");
        response["timing"] = new JsonArray("activation.start");
        package["effects"] = new JsonArray(response);
        Assert.Contains("激活开始响应", await Error(http, package));
        response["source"]!["commandResponse"] = "active";
        response["timing"] = new JsonArray("attack.roll");
        Assert.Contains("commandResponse", await Error(http, package));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task CommandPlayAreaRequiresAnActiveUserWithoutAttachment(bool active, bool attached)
    {
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var card = package["cards"]!.AsArray().Single(c => (string?)c!["id"] == "p1-card-01")!;
        card["commandUser"] = new JsonObject { ["anyFigure"] = true, ["duringActivation"] = active };
        card["commandStayInPlay"] = true;
        card["commandAttachToUserGroup"] = attached;
        Assert.Contains("独立留场", await Error(http, package));
    }

    [Fact]
    public async Task CommandRedrawRequiresDefeatAndFixedMovementNeedsActiveUser()
    {
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var card = package["cards"]!.AsArray().Single(c => (string?)c!["id"] == "p1-card-01")!;
        card["commandUser"] = new JsonObject { ["anyFigure"] = true };
        var play = Effect("card", "p1-card-01", """{"type":"extraMovement","points":1}""");
        play["timing"] = new JsonArray("card.commandPlay");
        play["cost"] = new JsonObject { ["movementPoints"] = 2 };
        package["effects"] = new JsonArray(play);
        Assert.Contains("movementPoints", await Error(http, package));
        var redraw = Effect("card", "p1-card-01", """{"type":"redrawSourceCommand"}""");
        redraw["source"]!["commandRedrawOnDefeat"] = new JsonArray("guard");
        package["effects"] = new JsonArray(redraw);
        Assert.Contains("commandRedrawOnDefeat", await Error(http, package));
        redraw["timing"] = new JsonArray("figure.defeated");
        redraw["source"]!["commandRedrawOnDefeat"] = new JsonArray("guard", "guard");
        Assert.Contains("commandRedrawOnDefeat", await Error(http, package));
    }

    [Fact]
    public async Task ReadySupportCannotRequireTheActiveFigureAsItsUser()
    {
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var card = package["cards"]!.AsArray().Single(c => (string?)c!["id"] == "p1-card-01")!;
        card["commandUser"] = new JsonObject { ["anyFigure"] = true, ["duringActivation"] = true };
        var response = Effect("card", "p1-card-01", """{"type":"exhaustGroup","groupRef":"source.groupId"}""");
        response["timing"] = new JsonArray("activation.start");
        response["source"]!["commandResponse"] = "support";
        package["effects"] = new JsonArray(response);
        Assert.Contains("commandResponse", await Error(http, package));
    }

    [Fact]
    public async Task DefeatActionRequiresActiveCommandUserAndUnrestrictedActions()
    {
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var card = package["cards"]!.AsArray().Single(c => (string?)c!["id"] == "p1-card-01")!;
        card["commandUser"] = new JsonObject { ["anyFigure"] = true };
        var bonus = Effect("card", "p1-card-01",
            """{"type":"extraAction","target":{"kind":"self"},"perHostileDefeat":true}""");
        bonus["timing"] = new JsonArray("card.commandPlay");
        package["effects"] = new JsonArray(bonus);
        Assert.Contains("perHostileDefeat", await Error(http, package));

        card["commandUser"]!["duringActivation"] = true;
        bonus["operations"]![0]!["actionKind"] = "move";
        Assert.Contains("perHostileDefeat", await Error(http, package));
    }

    [Fact]
    public async Task BeforeModifiersRequiresDefenderAndOneMove()
    {
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var card = package["cards"]!.AsArray().Single(c => (string?)c!["id"] == "p1-card-01")!;
        card["commandUser"] = new JsonObject { ["anyFigure"] = true };
        var response = Effect("card", "p1-card-01",
            """{"type":"move","mode":"voluntary","target":{"kind":"self"},"destination":{"kind":"playerChoice","objectKind":"space"}}""");
        response["timing"] = new JsonArray("attack.beforeModifiers");
        response["source"]!["commandResponse"] = "attacker";
        package["effects"] = new JsonArray(response);
        Assert.Contains("修正前窗口", await Error(http, package));

        response["source"]!["commandResponse"] = "defender";
        response["operations"] = new JsonArray(JsonNode.Parse("""{"type":"damage","amount":1}"""));
        Assert.Contains("修正前窗口", await Error(http, package));
    }

    [Fact]
    public async Task CommandFollowUpRequiresEarlierResponseFromSameCard()
    {
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var card = package["cards"]!.AsArray().Single(c => (string?)c!["id"] == "p1-card-01")!;
        card["commandUser"] = new JsonObject { ["anyFigure"] = true };
        var follow = Effect("card", "p1-card-01", """{"type":"damage","amount":1}""");
        follow["timing"] = new JsonArray("attack.after");
        follow["source"]!["commandFollowUp"] = true;
        package["effects"] = new JsonArray(follow);
        Assert.Contains("commandFollowUp", await Error(http, package));

        var response = follow.DeepClone();
        response["id"] = "response";
        response["source"] = JsonNode.Parse("""{"kind":"card","ref":"p1-card-01","commandResponse":"attacker"}""");
        package["effects"]!.AsArray().Add(response);
        Assert.Contains("commandFollowUp", await Error(http, package));

        response["timing"] = new JsonArray("attack.roll");
        follow["timing"] = new JsonArray("attack.dicePool");
        Assert.Contains("commandFollowUp", await Error(http, package));

        response["timing"] = new JsonArray("attack.declare");
        using var valid = await StoryDataTests.Import(http, package);
        Assert.True(valid.IsSuccessStatusCode, await valid.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ImportAcceptsSecondBatchTimingsAndManualReason()
    {
        using var http = app.CreateClient();
        var package = await Demo(http);
        var effect = Effect("card", "p1-card-01", """{"type":"damage","amount":1}""");
        effect["timing"] = JsonNode.Parse("""
            ["attack.beforeDeclare","attack.dicePool","attack.surgeSpend","attack.surgeResolve",
             "test.beforeRoll","test.roll","test.resolve","attack.resolve","defense.resolve","figure.beforeDefeat","interact.after",
             "rest.after","mission.start","effect.activate","deploy.cost","card.draw"]
            """);
        effect["fallbackReason"] = "等候玩家确认补给箱位置";
        package["effects"] = new JsonArray(effect);
        Assert.Contains("fallbackReason", await Error(http, package));

        effect["fallback"] = "manual";
        using var success = await StoryDataTests.Import(http, package);
        Assert.True(success.IsSuccessStatusCode, await success.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task AttackDiceChoiceOperationRequiresValidChoiceAtDeclaration()
    {
        using var http = app.CreateClient();
        var package = await Demo(http);
        package["id"] = "attack-dice-choice-test";
        var effect = Effect("unit", "p1-unit-1",
            """{"type":"setAttackDiceChoice","choice":{"count":2,"limits":{"strike":2}}}""");
        effect["timing"] = new JsonArray("attack.declare");
        package["effects"] = new JsonArray(effect);
        using var success = await StoryDataTests.Import(http, package);
        Assert.True(success.IsSuccessStatusCode, await success.Content.ReadAsStringAsync());

        effect["operations"] = new JsonArray(JsonNode.Parse(
            """{"type":"setAttackDiceChoice","choice":{"count":2,"limits":{"missing":2}}}"""));
        Assert.Contains("攻击骰选择规则无效", await Error(http, package));

        effect["operations"] = new JsonArray(JsonNode.Parse(
            """{"type":"setAttackDiceChoice","choice":{"count":2,"limits":{"strike":2}}}"""));
        effect["timing"] = new JsonArray("attack.roll");
        Assert.Contains("需要 attack.declare 时点", await Error(http, package));
    }

    [Fact]
    public async Task CompanionDeploymentRequiresASingleFigureUnit()
    {
        using var http = app.CreateClient();
        var package = await Demo(http);
        var companion = package["units"]!.AsArray().First(unit => (int?)unit!["figures"] == 1)!;
        var multiFigure = package["units"]!.AsArray().First(unit => (int?)unit!["figures"] > 1)!;
        var effect = Effect("unit", "p1-unit-1", """{"type":"defeat"}""");
        effect["operations"] = new JsonArray(new JsonObject
        {
            ["type"] = "deployCompanion",
            ["unitDefId"] = (string)companion["id"]!,
            ["owner"] = new JsonObject { ["kind"] = "self" }
        });
        package["effects"] = new JsonArray(effect);

        using var valid = await StoryDataTests.Import(http, package);
        Assert.True(valid.IsSuccessStatusCode, await valid.Content.ReadAsStringAsync());

        effect["operations"] = new JsonArray(new JsonObject
        {
            ["type"] = "deployCompanion",
            ["unitDefId"] = (string)multiFigure["id"]!,
            ["owner"] = new JsonObject { ["kind"] = "self" }
        });
        Assert.Contains("unitDefId", await Error(http, package));
    }

    [Theory]
    [MemberData(nameof(Operations))]
    public async Task ImportValidatesEachFrozenOperation(string legal, string illegal)
    {
        using var http = app.CreateClient();
        var package = await Demo(http);
        var valid = Effect("unit", "p1-unit-1", legal);
        package["effects"] = new JsonArray(valid);
        using var success = await StoryDataTests.Import(http, package);
        Assert.True(success.IsSuccessStatusCode, await success.Content.ReadAsStringAsync());

        var invalid = Effect("card", "p1-card-01", illegal);
        package["effects"]!.AsArray().Add(invalid);
        Assert.Contains("卡牌「补给箱（p1-card-01）」第 1 条效果", await Error(http, package));
    }

    [Theory]
    [InlineData("gt")]
    [InlineData("gte")]
    [InlineData("lt")]
    [InlineData("lte")]
    public async Task ImportAcceptsNumericComparisonBetweenReferences(string comparison)
    {
        using var http = app.CreateClient();
        var package = await Demo(http);
        var effect = Effect("unit", "p1-unit-1", """{"type":"defeat"}""");
        effect["conditions"] = new JsonObject
        {
            ["type"] = "compare",
            ["ref"] = "hand.p1.commandCount",
            ["operator"] = comparison,
            ["value"] = new JsonObject { ["ref"] = "hand.p2.commandCount" }
        };
        package["effects"] = new JsonArray(effect);

        using var result = await StoryDataTests.Import(http, package);
        Assert.True(result.IsSuccessStatusCode, await result.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("timing", """["after"]""", "时点")]
    [InlineData("timing", """[5]""", "timing")]
    [InlineData("target", """{"kind":"range","range":-1}""", "range")]
    [InlineData("target", """{"kind":"range","range":1,"objectKind":"unknown"}""", "objectKind")]
    [InlineData("target", """{"kind":"range","range":1,"includeSelf":1}""", "target")]
    [InlineData("target", """{"kind":"ally","sameGroupAs":" "}""", "sameGroupAs")]
    [InlineData("source", """{"kind":"unit","ref":"p1-unit-1","duringAnyActivation":true}""", "duringAnyActivation")]
    [InlineData("cost", """{"type":"action","amount":0,"movementPoints":0}""", "movementPoints")]
    [InlineData("cost", """{"movementPoints":1}""", "movementPoints")]
    [InlineData("cost", """{"type":"strain","amount":2,"actions":0}""", "cost")]
    [InlineData("target", """{"kind":"range","range":"1"}""", "range")]
    [InlineData("target", """{"kind":"self","tags":[null]}""", "tags")]
    [InlineData("conditions", """{"type":"all","all":[null]}""", "条件对象")]
    [InlineData("conditions", """{"type":"not"}""", "必填字段")]
    [InlineData("conditions", """{"type":"compare","ref":"damage","operator":"gt","value":"1"}""", "必填字段")]
    [InlineData("conditions", """{"type":"compare","ref":"damage","operator":"gt","value":{"ref":" "}}""", "必填字段")]
    [InlineData("conditions", """{"type":"markerCount","ref":"source.figure","card":"source.card","markerId":"charge","operator":"eq","value":0}""", "必填字段")]
    [InlineData("conditions", """{"type":"markerCount","target":{"kind":"self"},"markerId":"charge","operator":"eq","value":0}""", "必填字段")]
    [InlineData("conditions", """{"type":"markerCount","ref":"source.figure","target":{"kind":"playerChoice","objectKind":"deploymentGroup"},"markerId":"power","operator":"gte","value":2}""", "必填字段")]
    [InlineData("fallback", "\"automatic\"", "fallback")]
    [InlineData("orderBy", "\"unknown\"", "orderBy")]
    [InlineData("orderBy", "\"activePlayer\"", "orderBy")]
    public async Task InvalidEffectReportsItsSourceAndPosition(string key, string json, string field)
    {
        using var http = app.CreateClient();
        var package = await Demo(http);
        var valid = Effect("unit", "p1-unit-1", """{"type":"defeat"}""");
        valid["conditions"] = JsonNode.Parse("""
            {"type":"all","all":[
                {"type":"compare","ref":"damage","operator":"in","value":[0,1]},
                {"type":"lineOfSight","lineOfSight":true},
                {"type":"not","not":{"type":"cardState","state":"exhausted"}}
            ]}
            """);
        var invalid = Effect("unit", "p1-unit-1", """{"type":"defeat"}""");
        invalid["id"] = "second";
        invalid[key] = JsonNode.Parse(json);
        package["effects"] = new JsonArray(valid, invalid);

        var error = await Error(http, package);
        Assert.Contains("单位「", error);
        Assert.Contains("p1-unit-1", error);
        Assert.Contains("第 2 条效果", error);
        Assert.Contains(field, error);
    }

    [Fact]
    public async Task LegacyPackageAndManualEffectsRoundTrip()
    {
        using var http = app.CreateClient();
        var package = await Demo(http);
        using var legacy = await StoryDataTests.Import(http, package);
        legacy.EnsureSuccessStatusCode();
        var loaded = (await http.GetFromJsonAsync<JsonObject>("/api/packages/effect-demo"))!;
        Assert.False(loaded.ContainsKey("effects"));

        var effect = Effect("card", "p1-card-01",
            """{"type":"sequence","operations":[{"type":"carryBox"}]}""");
        package["effects"] = new JsonArray(effect);
        Assert.Contains("未知", await Error(http, package));
        effect["fallback"] = "choice";
        Assert.Contains("未知", await Error(http, package));
        effect["fallback"] = "manual";
        effect["timing"] = new JsonArray();
        using var manual = await StoryDataTests.Import(http, package);
        Assert.True(manual.IsSuccessStatusCode, await manual.Content.ReadAsStringAsync());
        loaded = (await http.GetFromJsonAsync<JsonObject>("/api/packages/effect-demo"))!;
        Assert.Equal("manual", (string?)loaded["effects"]?[0]?["fallback"]);
        Assert.Equal("carryBox", (string?)loaded["effects"]?[0]?["operations"]?[0]?["operations"]?[0]?["type"]);

        effect["operations"] = JsonNode.Parse("""[{"type":"strain","amount":-1}]""");
        Assert.Contains("amount", await Error(http, package));
        effect["operations"] = new JsonArray();
        using var textOnly = await StoryDataTests.Import(http, package);
        textOnly.EnsureSuccessStatusCode();
    }

    private static async Task<JsonObject> Demo(HttpClient http)
    {
        var package = (await http.GetFromJsonAsync<JsonObject>("/api/packages/demo"))!;
        package["id"] = "effect-demo";
        package["cards"]![0]!["name"] = "补给箱";
        package.Remove("effects");
        return package;
    }

    private static JsonObject Effect(string kind, string id, string operation) => new()
    {
        ["id"] = kind + "-effect",
        ["schemaVersion"] = 1,
        ["source"] = new JsonObject { ["kind"] = kind, ["ref"] = id },
        ["mode"] = "triggered",
        ["timing"] = new JsonArray("activation.start"),
        ["target"] = new JsonObject { ["kind"] = "self" },
        ["operations"] = new JsonArray(JsonNode.Parse(operation)),
        ["textZh"] = "处理步兵与补给箱。"
    };

    private static async Task<string> Error(HttpClient http, JsonObject package)
    {
        using var invalid = await StoryDataTests.Import(http, package);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        return (string)(await invalid.Content.ReadFromJsonAsync<JsonObject>())!["error"]!;
    }
}
