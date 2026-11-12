# Contributing to Modelryx NX Worker

Thank you for your interest in contributing to the Modelryx NX Worker project! This document provides guidelines and instructions for contributing.

## Code of Conduct

This project adheres to the Contributor Covenant Code of Conduct. By participating, you are expected to uphold this code.

## How to Contribute

### Reporting Bugs

Before creating bug reports, please check the issue list as you might find out that you don't need to create one. When you are creating a bug report, include as many details as possible:

* **Use a clear and descriptive title**
* **Describe the exact steps which reproduce the problem**
* **Provide specific examples to demonstrate the steps**
* **Describe the behavior you observed after following the steps**
* **Describe the behavior you expected to see instead and why**
* **Include screenshots and animated GIFs if possible**
* **Include your environment details** (.NET version, OS, etc.)

### Suggesting Enhancements

Enhancement suggestions are tracked as GitHub issues. When creating an enhancement suggestion, please include:

* **Use a clear and descriptive title**
* **Provide a step-by-step description of the suggested enhancement**
* **Provide specific examples to demonstrate the steps**
* **Describe the current behavior and expected behavior**
* **Explain why this enhancement would be useful**

### Pull Requests

* Fill in the required template
* Follow the C# styleguide
* End all files with a newline
* Avoid platform-dependent code

## Development Setup

### Prerequisites

* .NET 8.0 SDK or later
* PowerShell 5.1 or later (for test scripts)
* Visual Studio Code or Visual Studio 2022 (recommended)

### Building

```bash
dotnet restore
dotnet build
```

### Running Tests

```bash
# Run all SDK-free tests
dotnet test --project nx_worker/tests/Modelryx.NX.Tests/Modelryx.NX.Tests.csproj

# Run API tests
dotnet test --project nx_worker/tests/Modelryx.NX.ApiTests/Modelryx.NX.ApiTests.csproj
```

### Running the API

```bash
dotnet run --project nx_worker/src/Modelryx.NX.Api/Modelryx.NX.Api.csproj
```

## Styleguides

### C# Code Style

* Use PascalCase for class names, method names, and property names
* Use camelCase for local variables and parameters
* Use `using` statements for resource management
* Include XML documentation comments for public APIs
* Follow Microsoft C# Coding Conventions

### Commit Messages

* Use the present tense ("Add feature" not "Added feature")
* Use the imperative mood ("Move cursor to..." not "Moves cursor to...")
* Limit the first line to 72 characters or less
* Reference issues and pull requests liberally after the first line

### Documentation

* Use clear and concise language
* Include code examples where helpful
* Keep documentation up-to-date with code changes

## Project Structure

```
nx_worker/
├── src/
│   ├── Modelryx.NX.Adapter/         # NX adapter process
│   ├── Modelryx.NX.Api/             # REST API server
│   ├── Modelryx.NX.Core/            # Core functionality
│   ├── Modelryx.NX.Automation/      # Automation layer
│   ├── Modelryx.NX.Cli/             # CLI tools
│   └── Modelryx.NX.Preprocessor/    # Preprocessing utilities
├── tests/
│   ├── Modelryx.NX.Tests/           # Core tests
│   ├── Modelryx.NX.ApiTests/        # API tests
│   └── Modelryx.NX.FakeAdapter/     # Test adapter
├── scripts/                          # PowerShell scripts
└── fixtures/                         # Test fixtures
```

## Additional Notes

* Read the [README.md](README.md) for project overview
* Check [IMPLEMENTATION_PLAN.md](IMPLEMENTATION_PLAN.md) for development status
* The project maintains separation between NXOpen-dependent and SDK-free code

## Questions?

Feel free to open an issue with the question tag or reach out to the project maintainers.

---

Thank you for contributing to Modelryx NX Worker!
