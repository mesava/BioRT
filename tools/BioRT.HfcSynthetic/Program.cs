using BioRT.HfcSynthetic;

if (args.Length != 0)
{
    Console.Error.WriteLine("Synthetic fixtures only. No inputs accepted.");
    return 2;
}

Console.WriteLine(SyntheticDvhExport.Export());
return 0;
