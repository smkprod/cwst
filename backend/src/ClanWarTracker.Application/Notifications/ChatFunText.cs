namespace ClanWarTracker.Application.Notifications;

/// <summary>
/// Мелкие приколы бота в чате клана: /кубик, /кто, /предсказание. Тексты на языке
/// клана; выбор предсказания - по человеку и дню, чтобы повтор команды не «перекатывал».
/// </summary>
public sealed record ChatFunText(string WhoAnswer, string[] WhoPhrases, string WhoNeedPlayers, string WhoNeedQuestion,
    string PredictHead, string[] Predictions)
{
    public static ChatFunText For(BotText t) =>
        ReferenceEquals(t, BotText.Uk) ? Uk : ReferenceEquals(t, BotText.En) ? En : Ru;

    public static readonly string[] DiceEmoji = ["🎲", "🎯", "🏀", "⚽", "🎳", "🎰"];

    /// <summary>Какой кубик бросить: по слову после команды, иначе случайный.</summary>
    public static string Dice(string? arg, Random? rng = null)
    {
        var a = arg?.Trim().ToLowerInvariant() ?? "";
        if (DiceEmoji.Contains(a)) return a;
        if (a.StartsWith("дарт") || a.StartsWith("dart")) return "🎯";
        if (a.StartsWith("баскет") || a.StartsWith("basket")) return "🏀";
        if (a.StartsWith("футб") || a.StartsWith("foot") || a.StartsWith("soccer")) return "⚽";
        if (a.StartsWith("боул") || a.StartsWith("bowl")) return "🎳";
        if (a.StartsWith("казин") || a.StartsWith("слот") || a.StartsWith("casino") || a.StartsWith("slot")) return "🎰";
        if (a.StartsWith("куб") || a.StartsWith("dice")) return "🎲";
        return DiceEmoji[(rng ?? Random.Shared).Next(DiceEmoji.Length)];
    }

    /// <summary>Предсказание на сегодня: одно и то же весь день для одного человека.</summary>
    public string PredictionFor(long userId, DateTime utc)
    {
        // Своя арифметика, а не HashCode: тот перемешивается при каждом запуске процесса
        var seed = unchecked((ulong)userId * 2654435761UL + (ulong)utc.Date.DayNumber() * 40503UL);
        return Predictions[(int)(seed % (ulong)Predictions.Length)];
    }

    public static readonly ChatFunText Ru = new(
        "🔮 <b>{0}</b>\n\n{1}",
        ["Это {0}! Без вариантов 😎", "Звёзды говорят — {0} ✨", "Конечно же {0}. Кто ж ещё 🤷", "Бот всё посчитал: {0} 📊", "{0}, и это не обсуждается 👑"],
        "Мне не из кого выбирать: в боте пока мало игроков клана. Пусть привяжутся — /link #ТЕГ",
        "Спроси что-нибудь: /кто сегодня тащит КВ?",
        "🔮 <b>Предсказание на сегодня для {0}</b>\n\n{1}",
        [
            "Сегодня 4/4 и ни одного слива. Хог доедет до башни 🐷",
            "Соперник кинет Мегарыцаря в твой Огненный шар. Красиво будет 🔥",
            "Сегодня ты затащишь лодку. Клан запомнит этот день ⛵",
            "Будет зеркалка. Побеждает тот, кто первым не выдержит 🪞",
            "Бревно в последнюю секунду решит катку 🪵",
            "Сегодня тильт обходит тебя стороной. Играй смело 🧘",
            "Двойной эликсир на твоей стороне — жми до конца ⚡",
            "Три короны в первом же бою. Не благодари 👑",
            "Глава заметит твои медали. Готовь скриншот 📸",
            "Сегодня лучше играть колодой, которой давно не играл 🃏",
            "Скелеты принесут удачу. Особенно если их трое 💀",
            "Сыграй все 4 до обеда — и вечер свободен 😌",
        ]);

    public static readonly ChatFunText Uk = new(
        "🔮 <b>{0}</b>\n\n{1}",
        ["Це {0}! Без варіантів 😎", "Зірки кажуть — {0} ✨", "Звісно ж {0}. Хто ж іще 🤷", "Бот усе порахував: {0} 📊", "{0}, і це не обговорюється 👑"],
        "Мені нема з кого обирати: у боті поки мало гравців клану. Хай привʼяжуться — /link #ТЕГ",
        "Спитай щось: /хто сьогодні тягне КВ?",
        "🔮 <b>Передбачення на сьогодні для {0}</b>\n\n{1}",
        [
            "Сьогодні 4/4 і жодного зливу. Хог доїде до вежі 🐷",
            "Суперник кине Мегалицаря у твою Вогняну кулю. Буде красиво 🔥",
            "Сьогодні ти затягнеш човен. Клан запамʼятає цей день ⛵",
            "Буде дзеркалка. Перемагає той, хто перший не витримає 🪞",
            "Колода-бревно в останню секунду вирішить катку 🪵",
            "Сьогодні тільт обходить тебе стороною. Грай сміливо 🧘",
            "Подвійний еліксир на твоєму боці — тисни до кінця ⚡",
            "Три корони в першому ж бою. Не дякуй 👑",
            "Глава помітить твої медалі. Готуй скриншот 📸",
            "Сьогодні краще грати колодою, якою давно не грав 🃏",
            "Скелети принесуть удачу. Особливо якщо їх троє 💀",
            "Зіграй усі 4 до обіду — і вечір вільний 😌",
        ]);

    public static readonly ChatFunText En = new(
        "🔮 <b>{0}</b>\n\n{1}",
        ["It's {0}! No doubt 😎", "The stars say — {0} ✨", "{0}, obviously. Who else 🤷", "The bot ran the numbers: {0} 📊", "{0}, and that's final 👑"],
        "Nobody to pick from: few clan players are in the bot yet. Ask them to link — /link #TAG",
        "Ask something: /who carries the war today?",
        "🔮 <b>Today's prediction for {0}</b>\n\n{1}",
        [
            "4/4 today and no throws. The Hog reaches the tower 🐷",
            "Your opponent drops a Mega Knight right into your Fireball 🔥",
            "You carry the boat today. The clan will remember ⛵",
            "Mirror match incoming. First to blink loses 🪞",
            "A last-second Log decides the game 🪵",
            "Tilt skips you today. Play bold 🧘",
            "Double elixir is on your side — push to the end ⚡",
            "Three crowns in your very first battle. You're welcome 👑",
            "Your leader will notice your medals. Get a screenshot ready 📸",
            "Play a deck you haven't touched in a while today 🃏",
            "Skeletons bring luck today. Especially in threes 💀",
            "Play all 4 before lunch — evening is free 😌",
        ]);
}

internal static class DateFun
{
    public static int DayNumber(this DateTime d) => (int)(d.Ticks / TimeSpan.TicksPerDay);
}
