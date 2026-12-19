namespace EventToInsta.Publishing;

public sealed class UploadFailedException(string message, Exception? inner = null) : Exception(message, inner);
