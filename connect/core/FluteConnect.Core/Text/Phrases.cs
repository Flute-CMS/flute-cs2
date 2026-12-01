using System.Globalization;

namespace FluteConnect.Core.Text;

/// Player-facing phrases. Three languages, one table; `{0}` placeholders are string.Format.
public static class Phrases
{
    private static readonly Dictionary<string, (string En, string Ru, string Uk)> Table = new()
    {
        ["not_configured"] = ("The server is not connected to the site yet.", "Сервер ещё не подключён к сайту.", "Сервер ще не підключено до сайту."),
        ["site_unreachable"] = ("The site is unreachable, try again later.", "Сайт недоступен, попробуйте позже.", "Сайт недоступний, спробуйте пізніше."),
        ["link_usage"] = ("Usage: !link CODE — take the code from your profile on the site.", "Использование: !link КОД — код возьмите в профиле на сайте.", "Як прив’язати: !link КОД. Код є у вашому профілі на сайті."),
        ["link_ok_named"] = ("Account linked: {green}{0}{default}", "Аккаунт привязан: {green}{0}{default}", "Акаунт прив’язано: {green}{0}{default}"),
        ["link_pending"] = ("Almost done: confirm the link in your profile on the site.", "Почти готово: подтвердите привязку в профиле на сайте.", "Майже готово: підтвердьте прив’язку в профілі на сайті."),
        ["link_invalid"] = ("The code is wrong or expired — get a new one on the site.", "Код неверный или истёк — получите новый на сайте.", "Код неправильний або застарів. Візьміть новий на сайті."),
        ["already_linked"] = ("This Steam account is already linked to another site account.", "Этот Steam-аккаунт уже привязан к другому аккаунту на сайте.", "Цей Steam-акаунт уже прив’язаний до іншого акаунта на сайті."),
        ["balance"] = ("Balance: {green}{0}{default}", "Баланс: {green}{0}{default}", "Баланс: {green}{0}{default}"),
        ["not_linked"] = ("Your account is not linked. Type !link CODE (code is in your profile on the site).", "Аккаунт не привязан. Введите !link КОД (код — в профиле на сайте).", "Акаунт не прив’язано. Введіть !link КОД (код є у профілі на сайті)."),
        ["url"] = ("{0} {grey}(also printed to your console){default}", "{0} {grey}(продублировано в консоль){default}", "{0} {grey}(також виведено в консоль){default}"),
        ["login_hint"] = ("Sign-in link, valid {0} s. Do not share it — it logs in as you.", "Ссылка для входа, действует {0} с. Никому не передавайте — она входит под вашим аккаунтом.", "Посилання для входу, діє {0} с. Нікому його не давайте: з ним входять у ваш акаунт."),
        ["menu_disabled"] = ("The menu is turned off on this server.", "Меню на этом сервере отключено.", "Меню на цьому сервері вимкнено."),
        ["menu_empty"] = ("The site has no menu for this server.", "Для этого сервера на сайте нет меню.", "Для цього сервера на сайті немає меню."),
        ["confirm_yes"] = ("Yes", "Да", "Так"),
        ["confirm_no"] = ("No", "Нет", "Ні"),
        ["menu_on"] = ("On", "Вкл", "Увімк"),
        ["menu_off"] = ("Off", "Выкл", "Вимк"),
        ["banned"] = ("You are banned from this server: {0}", "Вы забанены на этом сервере: {0}", "Вас забанено на цьому сервері: {0}"),
        ["gagged"] = ("You cannot use chat: {0}", "Чат для вас заблокирован: {0}", "Чат для вас заблоковано: {0}"),
        ["cooldown"] = ("Please wait a moment.", "Подождите немного.", "Зачекайте трохи."),
        ["whitelist_denied"] = ("This server lets in whitelisted players only.", "Этот сервер пускает только по вайтлисту.", "Цей сервер пускає лише гравців з вайтлиста."),
        ["whitelist_site_down"] = ("The site is unreachable, so the whitelist cannot let you in now. Try again later.", "Сайт недоступен, вайтлист сейчас не может вас пустить. Попробуйте позже.", "Сайт недоступний, тому вайтлист зараз не може вас пустити. Спробуйте пізніше."),
    };

    /// The site's menu locale for a configured language: "uk" and "ua" (a common mistake) both mean Ukrainian.
    /// Anything else is passed through untouched.
    public static string Locale(string lang)
        => lang.StartsWith("uk", StringComparison.OrdinalIgnoreCase) || lang.StartsWith("ua", StringComparison.OrdinalIgnoreCase) ? "uk" : lang;

    public static string Get(string lang, string key, params object?[] args)
    {
        if (!Table.TryGetValue(key, out var p)) return key;
        var locale = Locale(lang);
        var template = locale == "uk" ? p.Uk : locale.StartsWith("ru", StringComparison.OrdinalIgnoreCase) ? p.Ru : p.En;
        // Not string.Format: the templates also carry {green}-style colour tags, which it rejects.
        for (var i = 0; i < args.Length; i++)
            template = template.Replace("{" + i.ToString(CultureInfo.InvariantCulture) + "}", Convert.ToString(args[i], CultureInfo.InvariantCulture), StringComparison.Ordinal);
        return template;
    }
}
