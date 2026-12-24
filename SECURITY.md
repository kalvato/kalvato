# Security

## Report a problem

Please do not open a public issue for a security problem. Open the **Security** tab of this repository and choose **Report a vulnerability**. Only the maintainers can read such a report.

It helps to know the version of Kalvato and .NET, the database, whether you use EF Core or SQL, the setup of the resource, and the steps that lead to the problem. A small sample is best.

## Supported versions

Fixes go into the latest version. Until 1.0, there is only one supported version.

## What counts

Kalvato is meant to keep these promises. Anything that breaks one of them is a security problem:

- Outside the Development environment, a panel without an authorization policy does not start, unless you wrote `AllowAnonymous()`.
- A user never gets a value that a permission, a policy, a scope or a tenant keeps from them. This includes lists, totals, search, sorting, exports, files, the history, questions and agents.
- A form changes only the fields that it shows to this user.
- Another website cannot make the browser of a signed-in user change anything.
- Rich text and uploaded files cannot run scripts in the panel.
- An agent and a question can never do more than the user they act for.

## What is up to your app

- Code that you write yourself, such as actions, hooks, custom conditions and widgets, runs with the full rights of your app.
- Kalvato cannot stop text inside a record from misleading a language model or an agent. Give agents a user with few rights.
- Anyone who can write to your database can also change the history.
