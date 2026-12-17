using System;
using System.Collections.Generic;

namespace FastSTRM.Configuration;

public class AccessControlRule
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;

    public List<string> Domains { get; set; } = new();

    public List<string> Clients { get; set; } = new();
}
