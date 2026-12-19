public class WolResult
{
    public bool IsWol           { get; set; }
    public bool IsLegacy        { get; set; }
    public string Tag           { get; set; } = "";   
    public string HtmlBlock     { get; set; } = "";   

    public static WolResult Normal() => new WolResult
    {
        IsWol = false,
        Tag = "Réveil normal",
        HtmlBlock = "<div style='color:#444;font-weight:bold;font-size:18px;'>Réveil normal</div><br>"
    };

    public static WolResult DepuisHibernation() => new WolResult
    {
        IsWol = false,
        Tag = "Hibernation",
        HtmlBlock =
            "<div style='color:#555;font-weight:bold;font-size:20px;'>Réveil depuis une veille prolongée (hibernation)</div><br>" +
            "<b>Source :</b> non identifiable — la demande a été reçue par le BIOS, Windows ne la journalise pas<br><br>"
    };

    public static WolResult DepuisS3() => new WolResult
    {
        IsWol = false,
        Tag = "Veille S3",
        HtmlBlock =
            "<div style='color:#555;font-weight:bold;font-size:20px;'>Réveil depuis une veille normale (S3)</div><br>" +
            "<b>Source :</b> non identifiable — Windows n'a pas écrit d'événement de source pour ce réveil<br><br>"
    };

    public static WolResult WolDetecte() => new WolResult
    {
        IsWol = true,
        Tag = "WOL probable",
        HtmlBlock =
            "<div style='color:green;font-weight:bold;font-size:20px;'>Wake-on-LAN probable</div><br>" +
            "<b>Source :</b> non identifiable — Windows ne journalise pas l'émetteur de la trame magique<br><br>"
    };

    public static WolResult WolLegacy() => new WolResult
    {
        IsWol = true,
        IsLegacy = true,
        Tag = "WOL probable",
        HtmlBlock =
            "<div style='color:green;font-weight:bold;font-size:20px;'>Wake-on-LAN probable</div><br>" +
            "<b>Source :</b> non identifiable — la carte ancienne ne journalise pas l'émetteur de la trame<br><br>"
    };
}

