using WakeMonitor;

namespace WakeMonitor
{
    public static class LegacyWolDetector
    {
        /// <summary>
        /// Sur une carte ancienne, Windows ne nomme pas la source du réveil : il dit
        /// « Inconnue ». On ne conclut au WOL que si Windows ne nomme ni bouton, ni
        /// périphérique, ni minuterie — et pas depuis une hibernation, où la demande
        /// est reçue par le BIOS et non par Windows.
        /// </summary>
        public static WolResult Detect(WakeInfo wake)
        {
            if (wake.DepuisHibernation)
                return WolResult.DepuisHibernation();

            // Veille normale (S3) : la source est inconnue, pas un WOL pour autant.
            if (wake.DepuisS3)
                return WolResult.DepuisS3();

            bool sourceMuette = wake.WakeSourceType == 0
                             && string.IsNullOrWhiteSpace(wake.WakeSourceText)
                             && string.IsNullOrWhiteSpace(wake.WakeTimerOwner);

            if (!sourceMuette)
                return WolResult.Normal();

            return WolResult.WolLegacy();
        }
    }
}
