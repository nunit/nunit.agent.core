# NUnit Agent Core

The `NUnit.Agent.Core` package provides all common features required in the agents maintained and distributed by NUnit.org. It's also available for third parties to use as a base for agents they create.

Use of `NUnit.Agent.Core` is not required to create an agent. Third-party agents may be based entirely on the interfaces defined in the `NUnit.Engine` package, but using `NUnit.Agent.Core` will reduce the amount of code that needs to be written and maintained.

When using `NUnit.Agent.Core`, it's important to keep in mind that the package is primarily intended for our own use. Consequently, we may make future changes that are incompatibile with your usage. Additionally, we will not accept feature requests or PRs for features outside the intended scope of this package. Of course, if this situation should arise, you are always free to fork the package and make your own modifications.

## Building

```
build -t Test
build -t Package
```

`build` wraps the [NUnit.Cake.Recipe](https://github.com/nunit/NUnit.Cake.Recipe) Cake script.
The GitHub Actions workflows follow the standard templates kept with the recipe, in
[NUnit.Cake.Recipe/templates/github-actions](https://github.com/nunit/NUnit.Cake.Recipe/tree/main/templates/github-actions).
