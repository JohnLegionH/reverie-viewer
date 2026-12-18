# Security

## Reporting a security problem

Please do **not** open a public issue for a security problem.

Report it privately through GitHub's private vulnerability reporting: on the repository page, open the **Security** tab
and choose **Report a vulnerability**. Include what you found, the viewer version, and the steps to reproduce it.

## The video helper

On Windows the program that plays video (`Viewer.MediaHelper`) runs with less than your own rights, because it reads data from sites the viewer does not control. It runs at low integrity with a restricted token: no administrator or other extra groups, and no privileges beyond passing through folders. It can write only in the `media-helper` folder the viewer makes for it in its data folder, in the memory it shares with the viewer for the picture, and in the unusual thing that is itself of low integrity and lets everyone write; your documents and settings, and the places other low-integrity programs may write to, are closed to it. It is **not** shut off from reading or from the network: it can read what you can read (including your files and the installed video pack) and can make network connections. If Windows will not start it this way, it is not started with your normal rights instead: the viewer says the video can't play and its log says why (`media.helper.start-refused`). On Linux the program runs with your own rights.

## What to expect

- Reverie Viewer is maintained on a best-effort basis. We will read every report and reply as soon as we can, but we
  cannot promise a response time.
- There is no bug bounty.
- Once a fix is released, we are happy to credit you in the release notes if you would like that.

## Supported versions

Only the newest release receives security fixes.
