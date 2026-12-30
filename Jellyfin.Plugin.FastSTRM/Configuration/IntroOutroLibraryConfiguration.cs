using System;

namespace FastSTRM.Configuration;

public sealed class IntroOutroLibraryConfiguration
{
    public Guid LibraryId { get; set; }

    public bool UseTheIntroDb { get; set; }

    public bool UseTheOtherDb { get; set; }

    public bool UseIntroDb { get; set; }
}
