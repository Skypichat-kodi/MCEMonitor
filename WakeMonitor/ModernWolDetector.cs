using WakeMonitor;

public static class ModernWolDetector
{
    public static WolResult Detect(WakeInfo wake, string localMac, WakeMonitorSettings opt)
    {
        // En hibernation, la demande de réveil est reçue par le BIOS : Windows ne
        // sait pas qui a appelé — ce n'est donc pas forcément un WOL.
        if (wake.DepuisHibernation)
            return WolResult.DepuisHibernation();

        // Veille normale (S3) : Windows n'écrit pas de Power-Troubleshooter sur
        // cette machine — la source est inconnue, ce n'est pas un WOL pour autant.
        if (wake.DepuisS3)
            return WolResult.DepuisS3();

        bool sourceMuette = wake.WakeSourceType == 0
                         && string.IsNullOrWhiteSpace(wake.WakeSourceText)
                         && string.IsNullOrWhiteSpace(wake.WakeTimerOwner);

        // Windows ne journalise pas l'émetteur d'une trame magique : la source reste
        // non identifiable. La dernière IP du cache ARP n'a rien à voir avec elle.
        return sourceMuette ? WolResult.WolDetecte() : WolResult.Normal();
    }
}
