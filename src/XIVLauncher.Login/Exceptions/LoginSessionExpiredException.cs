namespace XIVLauncher.Login.Exceptions;

public sealed class LoginSessionExpiredException
(
    string     message,
    Exception? innerException = null
) : Exception(message, innerException);
