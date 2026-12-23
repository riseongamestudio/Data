#import <Foundation/Foundation.h>
#import <GameKit/GameKit.h>
#import <UIKit/UIKit.h>
#import <CommonCrypto/CommonDigest.h>

typedef void (*ROCCloudCallback)(int, const char *);
static ROCCloudCallback rocListener;
static UIAlertController *rocDialog;
@interface ROCCloudRequest : NSObject
@property(nonatomic) int operation;
@property(nonatomic) ROCCloudCallback callback;
@property(nonatomic) BOOL dispatched;
@end
@implementation ROCCloudRequest
@end
static ROCCloudRequest *rocDialogRequest;
static NSMutableDictionary<NSNumber *, ROCCloudRequest *> *rocRequests;
static NSUInteger rocSession;
static NSUInteger rocGeneration;

static NSString *ROCHash(NSData *data) {
    unsigned char digest[CC_SHA256_DIGEST_LENGTH]; CC_SHA256(data.bytes, (CC_LONG)data.length, digest);
    NSMutableString *result = [NSMutableString string]; for (NSUInteger i = 0; i < CC_SHA256_DIGEST_LENGTH; i++) [result appendFormat:@"%02x", digest[i]]; return result;
}
static void ROCReply(int operation, ROCCloudCallback callback, id value, NSError *error, NSString *code, BOOL dispatched) {
    NSDictionary *result = error ? @{@"error": @{@"code": code ?: @"Unavailable", @"domain": error.domain, @"vendor": [@(error.code) stringValue], @"message": error.localizedDescription, @"dispatched": @(dispatched)}} : @{@"value": value ?: @""};
    NSData *data = [NSJSONSerialization dataWithJSONObject:result options:0 error:nil];
    NSString *text = [[NSString alloc] initWithData:data encoding:NSUTF8StringEncoding];
    callback(operation, text.UTF8String);
}
static NSError *ROCError(NSString *message) { return [NSError errorWithDomain:@"RiseOn.Data.Cloud" code:1 userInfo:@{NSLocalizedDescriptionKey: message}]; }
static void ROCFinish(ROCCloudRequest *request, id value, NSError *error, NSString *code) {
    if (rocRequests[@(request.operation)] != request) return;
    [rocRequests removeObjectForKey:@(request.operation)];
    ROCReply(request.operation, request.callback, value, error, code, request.dispatched);
}
static NSString *ROCReadCode(NSError *error) {
    if ([error.domain isEqualToString:GKErrorDomain] && (error.code == GKErrorCommunicationsFailure || error.code == GKErrorConnectionTimeout)) return @"Offline";
    if ([error.domain isEqualToString:NSURLErrorDomain]) {
        switch (error.code) {
            case NSURLErrorNotConnectedToInternet: case NSURLErrorNetworkConnectionLost: case NSURLErrorTimedOut:
            case NSURLErrorCannotFindHost: case NSURLErrorCannotConnectToHost: case NSURLErrorDNSLookupFailed:
                return @"Offline";
        }
    }
    NSError *underlying = error.userInfo[NSUnderlyingErrorKey];
    if ([error.domain isEqualToString:GKErrorDomain] && (error.code == GKErrorNotAuthenticated || error.code == GKErrorUbiquityContainerUnavailable)) return @"NotSignedIn";
    return underlying && underlying != error ? ROCReadCode(underlying) : @"Unavailable";
}
// Empty answers that were asked again since the start or the last account change.
static NSInteger rocEmptyReads;
static void ROCInvalidate(void) {
    ++rocGeneration; rocEmptyReads = 0;
    UIAlertController *dialog = rocDialog; rocDialog = nil; rocDialogRequest = nil;
    [dialog dismissViewControllerAnimated:YES completion:nil];
    // Invalidate the live managed session before completing its old waiters.
    if (rocListener) rocListener(0, "{}");
    for (ROCCloudRequest *request in rocRequests.allValues) {
        ROCFinish(request, nil, ROCError(@"iCloud identity changed."), @"SessionChanged");
    }
}
// The token is only compared with nil: it tells whether the device is signed in to iCloud with iCloud Drive on.
static BOOL ROCSignedInToICloud(void) { return NSFileManager.defaultManager.ubiquityIdentityToken != nil; }
@interface ROCCloudListener : NSObject<GKLocalPlayerListener>
@end
@implementation ROCCloudListener
- (void)player:(GKPlayer *)player didModifySavedGame:(GKSavedGame *)savedGame { if (rocListener) rocListener(0, "{}"); }
- (void)player:(GKPlayer *)player hasConflictingSavedGames:(NSArray<GKSavedGame *> *)savedGames { if (rocListener) rocListener(0, "{}"); }
- (void)identityChanged:(NSNotification *)notification { dispatch_async(dispatch_get_main_queue(), ^{ ROCInvalidate(); }); }
@end
static ROCCloudListener *rocObserver;

typedef void (^ROCReadCompletion)(NSDictionary *, NSArray<GKSavedGame *> *, NSError *);
static void ROCRead(NSString *filename, ROCReadCompletion completed) {
    [GKLocalPlayer.localPlayer fetchSavedGamesWithCompletionHandler:^(NSArray<GKSavedGame *> *all, NSError *error) {
        if (error) { completed(nil, nil, error); return; }
        if (all == nil) { completed(nil, nil, ROCError(@"GameKit returned no enumeration provenance.")); return; }
        NSMutableArray<GKSavedGame *> *games = [NSMutableArray array];
        for (GKSavedGame *game in all) if ([game.name isEqualToString:filename]) [games addObject:game];
        // Just after an install GameKit answers with an empty list for up to a second, although the cloud has a save.
        if (games.count == 0 && rocEmptyReads < 2) {
            ++rocEmptyReads;
            dispatch_after(dispatch_time(DISPATCH_TIME_NOW, NSEC_PER_SEC), dispatch_get_main_queue(), ^{ ROCRead(filename, completed); });
            return;
        }
        rocEmptyReads = 2;
        // iCloud can still be behind after that. GameKit then keeps both saves and reports a conflict.
        if (games.count == 0) { completed(@{@"context": @"missing", @"copies": @[]}, games, nil); return; }
        dispatch_group_t group = dispatch_group_create(); NSMutableArray *copies = [NSMutableArray array]; __block NSError *loadError;
        for (GKSavedGame *game in games) {
            dispatch_group_enter(group);
            [game loadDataWithCompletionHandler:^(NSData *data, NSError *error) {
                @synchronized(copies) {
                    if (error) loadError = error;
                    else if (data == nil) loadError = ROCError(@"A saved game returned nil data.");
                    else {
                        NSNumber *time = game.modificationDate ? @((long long)(game.modificationDate.timeIntervalSince1970 * 1000)) : @0;
                        NSString *identifier = [NSString stringWithFormat:@"%@:%@:%@", ROCHash(data), time, game.deviceName ?: @""];
                        [copies addObject:@{@"id": identifier, @"data": [data base64EncodedStringWithOptions:0], @"time": time, @"device": game.deviceName ?: NSNull.null}];
                    }
                }
                dispatch_group_leave(group);
            }];
        }
        dispatch_group_notify(group, dispatch_get_main_queue(), ^{
            if (loadError) { completed(nil, nil, loadError); return; }
            [copies sortUsingComparator:^NSComparisonResult(NSDictionary *a, NSDictionary *b) { return [a[@"id"] compare:b[@"id"]]; }];
            NSMutableArray *ids = [NSMutableArray array]; for (NSDictionary *copy in copies) [ids addObject:copy[@"id"]];
            NSString *context = ROCHash([[ids componentsJoinedByString:@"|"] dataUsingEncoding:NSUTF8StringEncoding]);
            completed(@{@"context": context, @"copies": copies}, games, nil);
        });
    }];
}
static UIViewController *ROCPresenter(void) {
    for (UIScene *scene in UIApplication.sharedApplication.connectedScenes) if (scene.activationState == UISceneActivationStateForegroundActive && [scene isKindOfClass:UIWindowScene.class]) {
        for (UIWindow *window in ((UIWindowScene *)scene).windows) if (window.isKeyWindow) {
            UIViewController *controller = window.rootViewController; while (controller.presentedViewController) controller = controller.presentedViewController; return controller;
        }
    }
    return nil;
}
static void ROCChoose(UIAlertController *dialog, ROCCloudRequest *request, NSString *choice) {
    [dialog dismissViewControllerAnimated:YES completion:^{
        if (rocDialog == dialog) { rocDialog = nil; rocDialogRequest = nil; }
        ROCFinish(request, choice, nil, nil);
    }];
}
extern "C" void ROCCloudCloseView(void) { dispatch_async(dispatch_get_main_queue(), ^{
    if (rocDialog == nil) return;
    ROCChoose(rocDialog, rocDialogRequest, @"later");
}); }
extern "C" void ROCCloudStop(void) {
    ++rocSession; ++rocGeneration; rocEmptyReads = 0; rocListener = nil;
    // Domain teardown drops native callbacks; managed Dispose completes its own waiters.
    [rocRequests removeAllObjects];
    if (rocObserver) { [GKLocalPlayer.localPlayer unregisterListener:rocObserver]; [NSNotificationCenter.defaultCenter removeObserver:rocObserver]; rocObserver = nil; }
    UIAlertController *dialog = rocDialog; rocDialog = nil; rocDialogRequest = nil;
    [dialog dismissViewControllerAnimated:NO completion:nil];
}
extern "C" void ROCCloudRun(int operation, const char *name, const char *arguments, ROCCloudCallback callback) {
    NSString *method = [NSString stringWithUTF8String:name]; NSData *data = [[NSString stringWithUTF8String:arguments] dataUsingEncoding:NSUTF8StringEncoding];
    NSError *parseError; NSDictionary *input = [NSJSONSerialization JSONObjectWithData:data options:0 error:&parseError];
    if (parseError) { ROCReply(operation, callback, nil, parseError, @"Unavailable", NO); return; }
    NSUInteger requestGeneration = rocGeneration; NSUInteger session = rocSession;
    dispatch_async(dispatch_get_main_queue(), ^{
        if (session != rocSession) return;
        if ([method isEqualToString:@"listen"]) {
            rocListener = callback;
            if (rocObserver == nil) { rocObserver = [ROCCloudListener new]; [GKLocalPlayer.localPlayer registerListener:rocObserver]; [NSNotificationCenter.defaultCenter addObserver:rocObserver selector:@selector(identityChanged:) name:NSUbiquityIdentityDidChangeNotification object:nil]; }
            return;
        }
        if (rocRequests == nil) rocRequests = [NSMutableDictionary dictionary];
        ROCCloudRequest *request = [ROCCloudRequest new]; request.operation = operation; request.callback = callback;
        rocRequests[@(operation)] = request;
        if (requestGeneration != rocGeneration) { ROCFinish(request, nil, ROCError(@"The iCloud account changed."), @"SessionChanged"); return; }
        if ([method isEqualToString:@"choose"]) {
            UIViewController *presenter = ROCPresenter();
            if (rocDialog || presenter == nil || [presenter isKindOfClass:UIAlertController.class]) { ROCFinish(request, nil, ROCError(@"Native dialog is busy or unavailable."), @"ViewError"); return; }
            NSArray *clouds = input[@"cloud"]; NSDictionary *device = input[@"local"];
            NSString *(^row)(NSDictionary *) = ^NSString *(NSDictionary *save) { return [save[@"detail"] length] ? [NSString stringWithFormat:@"%@ · %@", save[@"name"], save[@"detail"]] : save[@"name"]; };
            UIAlertController *dialog = [UIAlertController alertControllerWithTitle:input[@"title"] message:input[@"message"] preferredStyle:UIAlertControllerStyleAlert]; rocDialog = dialog; rocDialogRequest = request; __weak UIAlertController *weakDialog = dialog;
            UIAlertAction *local = [UIAlertAction actionWithTitle:row(device) style:UIAlertActionStyleDefault handler:^(UIAlertAction *action) { ROCChoose(weakDialog, request, @"local"); }]; local.enabled = [device[@"available"] boolValue]; [dialog addAction:local];
            for (NSUInteger index = 0; index < clouds.count; index++) {
                UIAlertAction *cloud = [UIAlertAction actionWithTitle:row(clouds[index]) style:UIAlertActionStyleDefault handler:^(UIAlertAction *action) { ROCChoose(weakDialog, request, [@(index) stringValue]); }];
                cloud.enabled = [clouds[index][@"available"] boolValue]; [dialog addAction:cloud];
            }
            [dialog addAction:[UIAlertAction actionWithTitle:input[@"later"] style:UIAlertActionStyleCancel handler:^(UIAlertAction *action) { ROCChoose(weakDialog, request, @"later"); }]];
            [presenter presentViewController:dialog animated:YES completion:nil]; return;
        }
        GKLocalPlayer *signedIn = GKLocalPlayer.localPlayer;
        if (!signedIn.isAuthenticated) { ROCFinish(request, nil, ROCError(@"The player is not signed in to Game Center."), @"NotSignedIn"); return; }
        if (!ROCSignedInToICloud()) { ROCFinish(request, nil, ROCError(@"The device is not signed in to iCloud, or iCloud Drive is off."), @"NotSignedIn"); return; }
        if ([method isEqualToString:@"player"]) { ROCFinish(request, signedIn.gamePlayerID, nil, nil); return; }
        BOOL (^same)(void) = ^BOOL { return GKLocalPlayer.localPlayer.isAuthenticated && [GKLocalPlayer.localPlayer.gamePlayerID isEqualToString:input[@"player"]]; };
        if (!same()) { ROCFinish(request, nil, ROCError(@"The Game Center player changed."), @"SessionChanged"); return; }
        // ROCInvalidate finishes every open request when the iCloud account changes, so a request that is still open belongs to the same account.
        ROCRead(input[@"filename"], ^(NSDictionary *remote, NSArray<GKSavedGame *> *games, NSError *error) { dispatch_async(dispatch_get_main_queue(), ^{
            if (rocRequests[@(operation)] != request) return;
            if (error) { ROCFinish(request, nil, error, ROCReadCode(error)); return; }
            if (!same()) { ROCFinish(request, nil, ROCError(@"The Game Center player changed."), @"SessionChanged"); return; }
            if ([method isEqualToString:@"read"]) {
                NSString *json = [[NSString alloc] initWithData:[NSJSONSerialization dataWithJSONObject:remote options:0 error:nil] encoding:NSUTF8StringEncoding]; ROCFinish(request, json, nil, nil); return;
            }
            if (![remote[@"context"] isEqualToString:input[@"context"]]) { ROCFinish(request, nil, ROCError(@"The cloud save changed before the write."), @"SessionChanged"); return; }
            NSData *payload = [[NSData alloc] initWithBase64EncodedString:input[@"data"] options:0];
            void (^written)(NSError *) = ^(NSError *writeError) { dispatch_async(dispatch_get_main_queue(), ^{
                ROCFinish(request, @"accepted", writeError, writeError ? ROCReadCode(writeError) : nil);
            }); };
            request.dispatched = YES;
            if (games.count > 1) [GKLocalPlayer.localPlayer resolveConflictingSavedGames:games withData:payload completionHandler:^(NSArray<GKSavedGame *> *resolved, NSError *resolveError) { written(resolveError); }];
            else [GKLocalPlayer.localPlayer saveGameData:payload withName:input[@"filename"] completionHandler:^(GKSavedGame *saved, NSError *saveError) { written(saveError); }];
        }); });
    });
}