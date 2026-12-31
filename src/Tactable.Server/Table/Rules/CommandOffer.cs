using Tactable.Server.Stories;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

// 出牌窗口里的一张候选手牌。Users 是能打出它的棋子，不需要使用者的牌只有一项 play。
internal sealed record CommandOffer(CardView Card, string Label, ChoiceOptionView[] Users, bool NamesUser)
{
    internal const string Prompt = "打出哪张指令牌？";
    internal const string Back = "@back";

    // 复制牌可以当成几张不同的牌打，要和实体牌自己的编号分开。
    internal string Id => Card.CommandOriginalDefId is null ? Card.Id : $"{Card.Id}:{Card.DefId}";

    internal ChoiceSourceView Source => new("card", Card.DefId!, Label);

    // 还没打出，只有持牌方知道是哪张。
    internal ChoiceSource PrivateSource(string seat) => new(Source, StoryVisibility.Only(seat));

    internal string UserPrompt => $"由哪枚棋子打出「{Label}」？";

    internal IEnumerable<ChoiceOptionView> Choices => Users.Select(user => user with { CardId = Card.Id });

    internal ChoiceOptionView[] UserChoices => [.. Choices, new(Back, "重新选牌")];

    internal static ChoiceOptionView[] List(IEnumerable<CommandOffer> offers) =>
        [.. offers.Select(offer => new ChoiceOptionView(offer.Id, offer.NamesUser && offer.Users is [{ } user]
            ? $"{user.Label} · {offer.Label}" : offer.Label) { CardId = offer.Card.Id, Source = offer.Source }), new(EffectRuntime.Skip, "本时点都不打")];
}
