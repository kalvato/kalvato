using System.Text;
using Kalvato.Files;

namespace Kalvato.Core.Tests;

public sealed class FileTests
{
    [Fact]
    public void Storage_request_is_signed_like_the_published_example()
    {
        // The "GET Object" example in the Amazon S3 documentation of Signature Version 4.
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://examplebucket.s3.amazonaws.com/test.txt");
        request.Headers.TryAddWithoutValidation("Range", "bytes=0-9");
        var options = new S3Options
        {
            Endpoint = new Uri("https://s3.amazonaws.com"),
            Bucket = "examplebucket",
            AccessKey = "AKIAIOSFODNN7EXAMPLE",
            SecretKey = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY",
        };

        S3FileStore.Sign(request, "/test.txt", "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", options, new DateTimeOffset(2013, 5, 24, 0, 0, 0, TimeSpan.Zero));

        Assert.EndsWith("Signature=f0e8bdb87c964420e857bd35b5d6ed310bd44f0170aba48dd91039c6036bdb41", request.Headers.GetValues("Authorization").Single());
    }

    [Fact]
    public async Task Local_store_keeps_files_inside_its_folder()
    {
        var folder = Directory.CreateTempSubdirectory("kalvato");
        try
        {
            var store = new LocalFileStore(folder.FullName);
            await store.SaveAsync("a/b.txt", new MemoryStream(Encoding.UTF8.GetBytes("hello")), "text/plain", TestContext.Current.CancellationToken);
            await using (var content = await store.OpenAsync("a/b.txt", TestContext.Current.CancellationToken))
            {
                Assert.Equal("hello", await new StreamReader(content!).ReadToEndAsync(TestContext.Current.CancellationToken));
            }

            await Assert.ThrowsAsync<KalvatoException>(() => store.OpenAsync("../secret.txt", TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<KalvatoException>(() => store.OpenAsync(Path.GetFullPath("/secret.txt"), TestContext.Current.CancellationToken));
            Assert.Null(await store.OpenAsync("a/none.txt", TestContext.Current.CancellationToken));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(".png", "<script>", false)]
    [InlineData(".pdf", "%PDF-1.7", true)]
    [InlineData(".txt", "hello", true)]
    [InlineData(".txt", "a\0b", false)]
    public void Content_must_fit_the_extension(string extension, string content, bool fits) =>
        Assert.Equal(fits, FileTypes.Fits(extension, Encoding.ASCII.GetBytes(content)));
}
