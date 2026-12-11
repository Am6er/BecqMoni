using System;
using BecquerelMonitor;

// Открывает .xml сборкой без новой модели ширины: OPEN-OK <тип кривой> либо OPEN-FAIL (код 1).
static class OpenProgram
{
    static int Main(string[] args)
    {
        try
        {
            DocEnergySpectrum doc = DocumentManager.GetInstance().OpenDocument(args[0]);
            if (doc == null) { Console.WriteLine("OPEN-FAIL null"); return 1; }
            FwhmCalibration f = doc.ActiveResultData.FwhmCalibration;
            Console.WriteLine("OPEN-OK " + (f == null ? "null" : f.GetType().Name));
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("OPEN-FAIL " + ex.GetType().Name + ": " + ex.Message);
            return 1;
        }
    }
}
