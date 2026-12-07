#import <objc/runtime.h>
#import "RiseOnDataCloud.mm"

static NSMutableDictionary *responses;
static NSMutableArray *checks;
static void (^heldRead)(NSArray<GKSavedGame *> *, NSError *);
static void (^heldWrite)(GKSavedGame *, NSError *);
static NSString *output;
static NSUInteger replies;
static void Check(BOOL condition, NSString *name) {
    [checks addObject:@{@"name": name, @"pass": @(condition)}];
    if (!condition) @throw [NSException exceptionWithName:@"ProbeFailure" reason:name userInfo:nil];
}
static void Result(int operation, const char *text) {
    if (!operation) return;
    ++replies;
    NSDictionary *value = [NSJSONSerialization JSONObjectWithData:[[NSString stringWithUTF8String:text] dataUsingEncoding:NSUTF8StringEncoding] options:0 error:nil];
    Check(responses[[@(operation) stringValue]] == nil, @"Each request completes exactly once"); responses[[@(operation) stringValue]] = value;
}
static id Token(id self, SEL command) { static NSUUID *token; if (!token) token = NSUUID.UUID; return token; }
static BOOL SignedIn(id self, SEL command) { return YES; }
static NSString *Player(id self, SEL command) { return @"probe-player"; }
static void Fetch(id self, SEL command, void (^completed)(NSArray<GKSavedGame *> *, NSError *)) { heldRead = completed; }
static void Save(id self, SEL command, NSData *data, NSString *name, void (^completed)(GKSavedGame *, NSError *)) { heldWrite = completed; }
static void Replace(id object, SEL selector, IMP implementation) {
    Class type = object_getClass(object); Method method = class_getInstanceMethod(type, selector);
    Check(method != NULL, NSStringFromSelector(selector)); class_replaceMethod(type, selector, implementation, method_getTypeEncoding(method));
}
static void Later(void (^action)(void)) {
    dispatch_after(dispatch_time(DISPATCH_TIME_NOW, NSEC_PER_MSEC * 150), dispatch_get_main_queue(), ^{ @try { action(); } @catch (NSException *exception) {
        NSDictionary *report = @{@"exception": exception.reason, @"checks": checks, @"responses": responses};
        [[NSJSONSerialization dataWithJSONObject:report options:NSJSONWritingPrettyPrinted error:nil] writeToFile:output atomically:YES];
        NSLog(@"PROBE_FAILED %@", exception); exit(1);
    } });
}
static NSString *Arguments(void) {
    NSError *error; NSString *identity = ROCIdentity(&error);
    NSDictionary *input = @{@"filename": @"probe", @"data": @"AQ==", @"context": @"apple-enumerated-empty", @"owner": @"IOS:probe-player", @"identity": identity};
    return [[NSString alloc] initWithData:[NSJSONSerialization dataWithJSONObject:input options:0 error:nil] encoding:NSUTF8StringEncoding];
}
static void Network(NSUInteger index) {
    NSArray *errors = @[
        [NSError errorWithDomain:NSURLErrorDomain code:NSURLErrorNotConnectedToInternet userInfo:nil],
        [NSError errorWithDomain:NSURLErrorDomain code:NSURLErrorNetworkConnectionLost userInfo:nil],
        [NSError errorWithDomain:NSURLErrorDomain code:NSURLErrorTimedOut userInfo:nil],
        [NSError errorWithDomain:NSURLErrorDomain code:NSURLErrorCannotFindHost userInfo:nil],
        [NSError errorWithDomain:NSURLErrorDomain code:NSURLErrorCannotConnectToHost userInfo:nil],
        [NSError errorWithDomain:NSURLErrorDomain code:NSURLErrorDNSLookupFailed userInfo:nil],
        [NSError errorWithDomain:GKErrorDomain code:GKErrorCommunicationsFailure userInfo:nil],
        [NSError errorWithDomain:GKErrorDomain code:GKErrorConnectionTimeout userInfo:nil],
        [NSError errorWithDomain:@"OtherVendor" code:42 userInfo:@{NSUnderlyingErrorKey: [NSError errorWithDomain:NSURLErrorDomain code:NSURLErrorNotConnectedToInternet userInfo:nil]}],
        [NSError errorWithDomain:GKErrorDomain code:GKErrorNotAuthenticated userInfo:nil],
        [NSError errorWithDomain:NSURLErrorDomain code:NSURLErrorServerCertificateUntrusted userInfo:nil]
    ];
    if (index == errors.count) {
        Check(rocRequests.count == 0, @"All native requests released"); ROCCloudStop();
        NSDictionary *report = @{@"checks": checks, @"responses": responses, @"networkCount": @(errors.count)};
        [[NSJSONSerialization dataWithJSONObject:report options:NSJSONWritingPrettyPrinted error:nil] writeToFile:output atomically:YES];
        NSLog(@"PROBE_OK checks=%lu", (unsigned long)checks.count); return;
    }
    int operation = 100 + (int)index; NSError *error = errors[index];
    ROCCloudRun(operation, "read", "{\"filename\":\"probe\"}", Result);
    Later(^{ Check(heldRead != nil, @"Bridge invoked GameKit fetch"); heldRead(nil, error); heldRead = nil;
        Later(^{ NSDictionary *wire = responses[[@(operation) stringValue]][@"error"];
            Check([wire[@"code"] isEqualToString:index < 9 ? @"Offline" : @"Unavailable"], @"Read classifies network failures without masking other errors");
            Check([wire[@"domain"] isEqualToString:error.domain] && [wire[@"vendor"] integerValue] == error.code, @"Vendor domain and code preserved");
            Network(index + 1);
        });
    });
}
static void ShutdownProbe(void) {
    ROCCloudRun(5, "read", "{\"filename\":\"probe\"}", Result);
    Later(^{ Check(heldRead != nil, @"Shutdown request is held"); ROCCloudStop(); heldRead(@[], nil); heldRead = nil;
        ROCCloudRun(6, "read", "{\"filename\":\"probe\"}", Result); ROCCloudStop();
        Later(^{ Check(responses[@"5"] == nil && responses[@"6"] == nil, @"Shutdown and queued teardown never call dead managed domain");
            ROCCloudRun(7, "read", "{\"filename\":\"probe\"}", Result); ROCInvalidate();
            Later(^{ Check([responses[@"7"][@"error"][@"code"] isEqualToString:@"StaleContext"], @"Queued request invalidation completes before dispatch"); Network(0); });
        });
    });
}
static void WriteProbe(BOOL dispatch) {
    int operation = dispatch ? 4 : 3;
    ROCCloudRun(operation, "write", Arguments().UTF8String, Result);
    Later(^{ Check(heldRead != nil, @"Write preflight is held");
        if (!dispatch) {
            [rocObserver identityChanged:nil];
            Later(^{ Check([responses[@"3"][@"error"][@"code"] isEqualToString:@"StaleContext"], @"Write before dispatch completes stale");
                Check(![responses[@"3"][@"error"][@"dispatched"] boolValue], @"Preflight is not dispatched"); heldRead(@[], nil); heldRead = nil;
                Later(^{ Check(heldWrite == nil, @"Late preflight never saves"); WriteProbe(YES); });
            }); return;
        }
        heldRead(@[], nil); heldRead = nil;
        Later(^{ Check(heldWrite != nil, @"Native write dispatched and held"); [rocObserver identityChanged:nil];
            Later(^{ Check([responses[@"4"][@"error"][@"code"] isEqualToString:@"UnknownOutcome"], @"Dispatched write invalidation completes unknown");
                Check([responses[@"4"][@"error"][@"dispatched"] boolValue], @"Unknown outcome retains dispatch evidence"); NSUInteger count = replies; heldWrite(nil, nil); heldWrite = nil;
                Later(^{ Check(replies == count, @"Late write cannot acknowledge old session"); ShutdownProbe(); });
            });
        });
    });
}
static void DialogProbe(void) {
    ROCCloudRun(2, "choose", "{\"title\":\"Probe\",\"local\":\"Device\",\"available\":true,\"cloud\":[{\"text\":\"Cloud\",\"available\":true}]}", Result);
    Later(^{ Check(rocDialog != nil, @"Native dialog is held"); UIAlertController *dialog = rocDialog; ROCCloudRequest *request = rocDialogRequest;
        [rocObserver identityChanged:nil];
        Later(^{ Check([responses[@"2"][@"error"][@"code"] isEqualToString:@"StaleContext"], @"Dialog identity change completes stale");
            Check(rocDialog == nil, @"Invalidated dialog released"); ROCChoose(dialog, request, @"local");
            Later(^{ WriteProbe(NO); });
        });
    });
}
@interface ProbeDelegate : UIResponder<UIApplicationDelegate>
@property(nonatomic,strong) UIWindow *window;
@end
@implementation ProbeDelegate
- (BOOL)application:(UIApplication *)application didFinishLaunchingWithOptions:(NSDictionary *)options {
    responses = [NSMutableDictionary dictionary]; checks = [NSMutableArray array];
    output = [NSSearchPathForDirectoriesInDomains(NSDocumentDirectory, NSUserDomainMask, YES).firstObject stringByAppendingPathComponent:@"native-wire.json"];
    self.window = [[UIWindow alloc] initWithFrame:UIScreen.mainScreen.bounds]; self.window.rootViewController = [UIViewController new]; [self.window makeKeyAndVisible];
    Later(^{
        Replace(NSFileManager.defaultManager, @selector(ubiquityIdentityToken), (IMP)Token);
        Replace(GKLocalPlayer.localPlayer, @selector(isAuthenticated), (IMP)SignedIn);
        Replace(GKLocalPlayer.localPlayer, @selector(gamePlayerID), (IMP)Player);
        Replace(GKLocalPlayer.localPlayer, @selector(fetchSavedGamesWithCompletionHandler:), (IMP)Fetch);
        Replace(GKLocalPlayer.localPlayer, @selector(saveGameData:withName:completionHandler:), (IMP)Save);
        ROCCloudRun(0, "listen", "{}", Result); ROCCloudRun(1, "read", "{\"filename\":\"probe\"}", Result);
        Later(^{
            // Drive identity changes explicitly while the probe owns the mocked account.
            [NSNotificationCenter.defaultCenter removeObserver:rocObserver name:NSUbiquityIdentityDidChangeNotification object:nil];
            Check(heldRead != nil, @"Read is held"); [rocObserver identityChanged:nil];
            Later(^{ Check([responses[@"1"][@"error"][@"code"] isEqualToString:@"StaleContext"], @"Read identity change completes stale"); NSUInteger count = replies;
                heldRead(@[], nil); heldRead = nil;
                Later(^{ Check(replies == count, @"Late read is cleanup only"); DialogProbe(); });
            });
        });
    }); return YES;
}
@end
int main(int argc, char **argv) { @autoreleasepool { @try { return UIApplicationMain(argc, argv, nil, NSStringFromClass(ProbeDelegate.class)); } @catch (NSException *exception) { NSLog(@"PROBE_ERROR %@", exception); return 1; } } }
