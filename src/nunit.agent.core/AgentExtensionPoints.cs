// Copyright (c) Charlie Poole, Rob Prouse and Contributors. MIT License - see LICENSE.txt

using NUnit.Engine.Extensibility;
using NUnit.Extensibility;

// ExtensionPoints supported by the agent
[assembly: ExtensionPoint("/NUnit/Agent/FrameworkDrivers", typeof(IDriverFactory),
    Description = "Factories for drivers that run tests written with frameworks other than NUnit 3 and 4.")]
