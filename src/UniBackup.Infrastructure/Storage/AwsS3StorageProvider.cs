using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.S3.Transfer;
using UniBackup.Core.Common;
using UniBackup.Core.Interfaces;
using UniBackup.Core.Models;
using Serilog;

namespace UniBackup.Infrastructure.Storage;

public class AwsS3StorageProvider : IStorageProvider
{
    public string Name => "s3";

    public bool IsEnabled(AppConfig config) => config.Aws.Enabled;

    private (AmazonS3Client Client, RegionEndpoint Region) CreateClient(AppConfig config)
    {
        var region = RegionEndpoint.GetBySystemName(config.Aws.Region);
        var s3Config = new AmazonS3Config
        {
            RegionEndpoint = region,
            Timeout = TimeSpan.FromSeconds(300),
            MaxErrorRetry = 3
        };

        if (!string.IsNullOrWhiteSpace(config.Aws.ServiceUrl))
        {
            s3Config.ServiceURL = config.Aws.ServiceUrl;
            s3Config.ForcePathStyle = config.Aws.ForcePathStyle;
        }

        if (config.Proxy.Enabled && !string.IsNullOrWhiteSpace(config.Proxy.ProxyUrl))
        {
            s3Config.SetWebProxy(new System.Net.WebProxy(config.Proxy.ProxyUrl)
            {
                Credentials = !string.IsNullOrWhiteSpace(config.Proxy.Username)
                    ? new System.Net.NetworkCredential(config.Proxy.Username, config.Proxy.Password)
                    : null
            });
        }

        if (!string.IsNullOrWhiteSpace(config.Aws.AccessKeyId) && !string.IsNullOrWhiteSpace(config.Aws.SecretAccessKey))
        {
            var credentials = new BasicAWSCredentials(config.Aws.AccessKeyId, config.Aws.SecretAccessKey);
            return (new AmazonS3Client(credentials, s3Config), region);
        }

        // Fall back to IAM Role / EC2 Instance Profile / AWS Credential Chain
        return (new AmazonS3Client(s3Config), region);
    }

    public async Task<Result<DestinationRunResult>> UploadAsync(
        AppConfig config,
        BackupJob job,
        string localFilePath,
        string? targetFolderOverride = null,
        IProgress<(long uploadedBytes, long totalBytes)>? progress = null,
        CancellationToken ct = default)
    {
        var result = new DestinationRunResult
        {
            Destination = Name,
            Status = "FAILED"
        };

        if (!File.Exists(localFilePath))
            return Result<DestinationRunResult>.Failure($"Archive file does not exist: {localFilePath}");

        var fileInfo = new FileInfo(localFilePath);
        var sw = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            var (s3Client, _) = CreateClient(config);
            using (s3Client)
            {
                var rawPrefix = targetFolderOverride ?? DestinationFolders.Resolve(Name, config, job);
                var prefix = rawPrefix.Replace('\\', '/').Trim('/');
                var key = string.IsNullOrEmpty(prefix) ? fileInfo.Name : $"{prefix}/{fileInfo.Name}";
                result.TargetLocation = $"s3://{config.Aws.BucketName}/{key}";

                Log.Information("[AWS S3] Uploading {File} ({Size}) to {TargetLocation}...",
                    fileInfo.Name, FormattingUtils.FormatBytes(fileInfo.Length), result.TargetLocation);

                var transferUtilConfig = new TransferUtilityConfig
                {
                    MinSizeBeforePartUpload = config.Aws.MultipartChunkMb * 1024L * 1024L,
                    ConcurrentServiceRequests = 5
                };

                using var transferUtil = new TransferUtility(s3Client, transferUtilConfig);
                var uploadRequest = new TransferUtilityUploadRequest
                {
                    BucketName = config.Aws.BucketName,
                    Key = key,
                    FilePath = localFilePath,
                    StorageClass = S3StorageClass.FindValue(config.Aws.StorageClass),
                    PartSize = config.Aws.MultipartChunkMb * 1024L * 1024L
                };

                uploadRequest.UploadProgressEvent += (s, e) =>
                {
                    progress?.Report((e.TransferredBytes, e.TotalBytes));
                };

                await transferUtil.UploadAsync(uploadRequest, ct);

                sw.Stop();
                result.Status = "SUCCESS";
                result.BytesUploaded = fileInfo.Length;
                result.DurationSeconds = sw.Elapsed.TotalSeconds;

                Log.Information("[AWS S3] Upload completed successfully in {Duration} ({Speed})",
                    FormattingUtils.FormatDuration(sw.Elapsed),
                    FormattingUtils.FormatSpeed(fileInfo.Length, sw.Elapsed));

                return Result<DestinationRunResult>.Success(result);
            }
        }
        catch (OperationCanceledException)
        {
            result.ErrorMessage = "Upload cancelled by user.";
            return Result<DestinationRunResult>.Failure(result.ErrorMessage);
        }
        catch (Exception ex)
        {
            sw.Stop();
            result.DurationSeconds = sw.Elapsed.TotalSeconds;
            result.ErrorMessage = ex.Message;
            Log.Error(ex, "[AWS S3] Upload failed for {File}: {Error}", fileInfo.Name, ex.Message);
            return Result<DestinationRunResult>.Failure(ex.Message);
        }
    }

    private static bool IsBackupFile(string key) =>
        key.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
        key.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) ||
        key.EndsWith(".trn", StringComparison.OrdinalIgnoreCase) ||
        key.EndsWith(".ubenc", StringComparison.OrdinalIgnoreCase) ||
        key.EndsWith(".sql", StringComparison.OrdinalIgnoreCase) ||
        key.EndsWith(".dump", StringComparison.OrdinalIgnoreCase) ||
        key.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ||
        key.EndsWith(".sqlite", StringComparison.OrdinalIgnoreCase) ||
        key.EndsWith(".db", StringComparison.OrdinalIgnoreCase);

    public async Task<Result<List<CloudArchiveItem>>> ListArchivesAsync(
        AppConfig config,
        string? folderPrefix = null,
        CancellationToken ct = default)
    {
        var archives = new List<CloudArchiveItem>();
        try
        {
            var (s3Client, _) = CreateClient(config);
            using (s3Client)
            {
                var rawPrefix = folderPrefix ?? config.Aws.S3Prefix ?? "";
                var prefix = rawPrefix.Replace('\\', '/').Trim('/');
                var request = new ListObjectsV2Request
                {
                    BucketName = config.Aws.BucketName,
                    Prefix = string.IsNullOrEmpty(prefix) ? null : prefix + "/"
                };

                ListObjectsV2Response response;
                do
                {
                    ct.ThrowIfCancellationRequested();
                    response = await s3Client.ListObjectsV2Async(request, ct);

                    foreach (var obj in response.S3Objects)
                    {
                        if (IsBackupFile(obj.Key))
                        {
                            archives.Add(new CloudArchiveItem
                            {
                                Destination = Name,
                                KeyOrId = obj.Key,
                                DisplayName = Path.GetFileName(obj.Key),
                                CloudFolder = Path.GetDirectoryName(obj.Key)?.Replace('\\', '/') ?? "",
                                SizeBytes = obj.Size,
                                LastModified = obj.LastModified,
                                ServerIpOrTag = config.Aws.BucketName
                            });
                        }
                    }

                    request.ContinuationToken = response.NextContinuationToken;
                } while (response.IsTruncated);

                return Result<List<CloudArchiveItem>>.Success(archives.OrderByDescending(a => a.LastModified).ToList());
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[AWS S3] Failed to list archives in {Bucket}: {Error}", config.Aws.BucketName, ex.Message);
            return Result<List<CloudArchiveItem>>.Failure($"S3 list error: {ex.Message}");
        }
    }

    public async Task<Result> DownloadAsync(
        AppConfig config,
        string keyOrId,
        string destinationFilePath,
        IProgress<(long downloadedBytes, long totalBytes)>? progress = null,
        CancellationToken ct = default)
    {
        try
        {
            var (s3Client, _) = CreateClient(config);
            using (s3Client)
            {
                var dir = Path.GetDirectoryName(destinationFilePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                using var transferUtil = new TransferUtility(s3Client);
                var downloadRequest = new TransferUtilityDownloadRequest
                {
                    BucketName = config.Aws.BucketName,
                    Key = keyOrId,
                    FilePath = destinationFilePath
                };

                downloadRequest.WriteObjectProgressEvent += (s, e) =>
                {
                    progress?.Report((e.TransferredBytes, e.TotalBytes));
                };

                await transferUtil.DownloadAsync(downloadRequest, ct);
                return Result.Success();
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[AWS S3] Download failed for key {Key}: {Error}", keyOrId, ex.Message);
            return Result.Failure($"Download failed: {ex.Message}");
        }
    }

    public async Task<Result<int>> CleanupRetentionAsync(
        AppConfig config,
        string targetFolder,
        int retentionDays,
        CancellationToken ct = default)
    {
        if (retentionDays <= 0) return Result<int>.Success(0);

        var deletedCount = 0;
        try
        {
            var (s3Client, _) = CreateClient(config);
            using (s3Client)
            {
                var cutoff = DateTime.UtcNow.AddDays(-retentionDays);
                var rawPrefix = targetFolder ?? "";
                var prefix = rawPrefix.Replace('\\', '/').Trim('/');
                var listPrefix = string.IsNullOrEmpty(prefix) ? null : prefix + "/";

                var request = new ListObjectsV2Request
                {
                    BucketName = config.Aws.BucketName,
                    Prefix = listPrefix
                };

                var toDelete = new List<KeyVersion>();
                ListObjectsV2Response response;
                do
                {
                    ct.ThrowIfCancellationRequested();
                    response = await s3Client.ListObjectsV2Async(request, ct);

                    foreach (var obj in response.S3Objects)
                    {
                        if (obj.Key.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && obj.LastModified < cutoff)
                        {
                            toDelete.Add(new KeyVersion { Key = obj.Key });
                        }
                    }

                    request.ContinuationToken = response.NextContinuationToken;
                } while (response.IsTruncated);

                if (toDelete.Count > 0)
                {
                    Log.Information("[AWS S3] Pruning {Count} archives older than {Days} days under {Prefix}",
                        toDelete.Count, retentionDays, listPrefix ?? "(root)");

                    foreach (var chunk in toDelete.Chunk(1000))
                    {
                        var deleteRequest = new DeleteObjectsRequest
                        {
                            BucketName = config.Aws.BucketName,
                            Objects = chunk.ToList()
                        };

                        var deleteResponse = await s3Client.DeleteObjectsAsync(deleteRequest, ct);
                        deletedCount += deleteResponse.DeletedObjects.Count;
                    }
                }

                return Result<int>.Success(deletedCount);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[AWS S3] Retention cleanup failed: {Error}", ex.Message);
            return Result<int>.Failure($"S3 cleanup error: {ex.Message}");
        }
    }

    public async Task<Result> DeleteAsync(AppConfig config, string keyOrId, CancellationToken ct = default)
    {
        try
        {
            var (s3Client, _) = CreateClient(config);
            using (s3Client)
            {
                await s3Client.DeleteObjectAsync(new DeleteObjectRequest
                {
                    BucketName = config.Aws.BucketName,
                    Key = keyOrId
                }, ct);
                return Result.Success();
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[AWS S3] Delete failed for {Key}: {Error}", keyOrId, ex.Message);
            return Result.Failure($"S3 delete error: {ex.Message}");
        }
    }

    public async Task<Result<int>> AbortMultipartUploadsOlderThanAsync(AppConfig config, TimeSpan maxAge, CancellationToken ct = default)
    {
        try
        {
            var (s3Client, _) = CreateClient(config);
            using (s3Client)
            {
                var cutoff = DateTime.UtcNow - maxAge;
                var aborted = 0;
                var listReq = new ListMultipartUploadsRequest { BucketName = config.Aws.BucketName };
                ListMultipartUploadsResponse resp;
                do
                {
                    ct.ThrowIfCancellationRequested();
                    resp = await s3Client.ListMultipartUploadsAsync(listReq, ct);
                    foreach (var u in resp.MultipartUploads)
                    {
                        if (u.Initiated < cutoff)
                        {
                            await s3Client.AbortMultipartUploadAsync(new AbortMultipartUploadRequest
                            {
                                BucketName = config.Aws.BucketName,
                                Key = u.Key,
                                UploadId = u.UploadId
                            }, ct);
                            aborted++;
                        }
                    }
                    listReq.KeyMarker = resp.NextKeyMarker;
                    listReq.UploadIdMarker = resp.NextUploadIdMarker;
                } while (resp.IsTruncated);

                return Result<int>.Success(aborted);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[AWS S3] Aborting multipart uploads failed: {Error}", ex.Message);
            return Result<int>.Failure($"Abort multipart uploads error: {ex.Message}");
        }
    }

    public async Task<Result> ValidateConnectionAsync(AppConfig config, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(config.Aws.BucketName))
            return Result.Failure("AWS S3 bucket name is empty.");

        try
        {
            var (s3Client, _) = CreateClient(config);
            using (s3Client)
            {
                var listReq = new ListObjectsV2Request
                {
                    BucketName = config.Aws.BucketName,
                    MaxKeys = 1
                };
                await s3Client.ListObjectsV2Async(listReq, ct);

                // Probe test file creation and deletion
                var probeKey = $"probe_{Guid.NewGuid():N}.tmp";
                try
                {
                    await s3Client.PutObjectAsync(new PutObjectRequest
                    {
                        BucketName = config.Aws.BucketName,
                        Key = probeKey,
                        ContentBody = "probe"
                    }, ct);
                }
                finally
                {
                    try
                    {
                        await s3Client.DeleteObjectAsync(new DeleteObjectRequest
                        {
                            BucketName = config.Aws.BucketName,
                            Key = probeKey
                        }, CancellationToken.None);
                    }
                    catch { }
                }

                return Result.Success();
            }
        }
        catch (Exception ex)
        {
            return Result.Failure($"AWS S3 validation failed: {ex.Message}");
        }
    }
}
