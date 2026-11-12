# Security Policy

## Reporting Security Vulnerabilities

**Do not open public issues for security vulnerabilities.**

If you discover a security vulnerability in the Modelryx NX Worker, please report it by emailing the maintainers privately. You can contact us through:

1. GitHub Security Advisory: If available, use [GitHub's private vulnerability reporting feature](https://docs.github.com/en/code-security/security-advisories/guidance-on-reporting-and-writing-information-about-vulnerabilities/privately-reporting-a-security-vulnerability)

2. Private Email: Contact the project maintainers directly with details of the vulnerability

Please include:
- A description of the vulnerability
- Steps to reproduce the issue
- Potential impact and severity assessment
- Any proposed fixes or workarounds

We will acknowledge your report within 48 hours and work with you to verify and address the issue.

## Vulnerability Disclosure

Once a vulnerability has been verified and a fix is available, we will:

1. Create a security advisory on GitHub
2. Release a patched version
3. Publish release notes with security details
4. Credit the reporter (unless they prefer anonymity)

## Supported Versions

The following versions of Modelryx NX Worker are currently supported:

| Version | Supported          | End of Support |
| ------- | ------------------ | -------------- |
| 1.0.x   | ✅ Yes             | TBD            |

## Security Best Practices

### Using Modelryx NX Worker

1. **API Key Management**
   - Store the `Worker:ApiKey` securely using environment variables or secrets management
   - Rotate keys regularly
   - Never commit API keys to version control

2. **Network Security**
   - Run the API behind a reverse proxy (nginx, Apache, etc.)
   - Use HTTPS/TLS for all communication
   - Implement proper firewall rules
   - Restrict API access to authorized users

3. **NX Processing**
   - Run the NX adapter on a secure, isolated machine
   - Limit NX file access to authorized sources
   - Monitor adapter process execution
   - Keep Siemens NX updated with latest security patches

4. **Data Handling**
   - Validate all input files
   - Monitor temporary workspace cleanup
   - Log access and modifications to sensitive data
   - Use secure deletion for sensitive temporary files

5. **Dependencies**
   - Keep .NET SDK updated
   - Monitor NuGet package updates
   - Review dependency changelogs for security issues
   - Run security scanning tools regularly

### Development Security

1. **Code Review**
   - All changes go through peer review
   - Security-focused code review is required
   - Static analysis tools are run automatically

2. **Testing**
   - Unit tests verify security-critical functionality
   - Integration tests validate security boundaries
   - Fuzz testing is performed on input parsing

3. **Dependencies**
   - Regularly audit NuGet dependencies
   - Use GitHub Dependabot for automated updates
   - Review new dependency security records

## Security Advisories

We publish security advisories through GitHub Security Advisories. Subscribe to repository security updates to be notified of vulnerabilities.

## General Security Guidelines

### For Administrators

- Regularly update Modelryx and all dependencies
- Monitor API logs for suspicious activity
- Implement network segmentation
- Use strong authentication for API keys
- Regular security audits and penetration testing

### For Developers

- Follow secure coding practices
- Validate and sanitize all inputs
- Use parameterized queries/APIs
- Avoid hardcoding secrets
- Keep security dependencies updated

## Security Research

If you're conducting security research or a security assessment on Modelryx NX Worker, please:

1. Disclose findings responsibly
2. Work with maintainers to verify and address issues
3. Avoid public disclosure until a fix is available
4. Allow 90 days for patching and release

## Additional Resources

- [Microsoft Security Best Practices for .NET](https://docs.microsoft.com/en-us/dotnet/standard/security/)
- [OWASP Top 10](https://owasp.org/www-project-top-ten/)
- [NuGet Security Documentation](https://docs.microsoft.com/en-us/nuget/concepts/security-best-practices)

## Questions?

If you have any security-related questions, please reach out to the maintainers privately rather than opening a public issue.

---

Last updated: 2026-11-12
