# Security

## Reporting a security problem

Please do **not** open a public issue for a security problem.

Report it privately through GitHub's private vulnerability reporting: on the repository page, open the **Security** tab
and choose **Report a vulnerability**. Include what you found, the viewer version, and the steps to reproduce it.

## The video helper

On Windows the program that plays video (`Viewer.MediaHelper`) runs with less than your own rights, because it reads data from sites the viewer does not control. It runs at low integrity with a restricted token: no administrator or other extra groups, and no privileges beyond passing through folders. Low integrity keeps it from writing to ordinary places in your profile, the folder that starts programs with Windows among them. It is **not** shut off from the rest: it can read what you can read (including your files), it can reach any network address, and it can write to low-integrity places (such as `AppData\LocalLow` and the `media-helper` folder the viewer makes for it in its data folder). If Windows will not start it this way, it is not started with your normal rights instead: the viewer says that Windows would not start the video player with reduced rights, and its log says why (`media.helper.start-refused`). On Linux the program runs with your own rights.

## What to expect

- Reverie Viewer is maintained on a best-effort basis. We will read every report and reply as soon as we can, but we
  cannot promise a response time.
- There is no bug bounty.
- Once a fix is released, we are happy to credit you in the release notes if you would like that.

## Supported versions

Only the newest release receives security fixes.
