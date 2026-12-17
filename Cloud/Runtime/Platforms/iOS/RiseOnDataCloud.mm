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
    return underlying && underlying != error ? ROCReadCode(underlying) : @"Unavailable";
}
static void ROCInvalidate(void) {
    ++rocGeneration;
    UIAlertController *dialog = rocDialog; rocDialog = nil; rocDialogRequest = nil;
    [dialog dismissViewControllerAnimated:YES completion:nil];
    // Invalidate the live managed session before completing its old waiters.
    if (rocListener) rocListener(0, "{}");
    for (ROCCloudRequest *request in rocRequests.allValues) {
        ROCFinish(request, nil, ROCError(@"iCloud identity changed."), request.dispatched ? @"UnknownOutcome" : @"StaleContext");
    }
}
static NSString *ROCIdentity(NSError **error) {
    id token = NSFileManager.defaultManager.ubiquityIdentityToken;
    if (token == nil) { if (error) *error = ROCError(@"iCloud is unavailable or signed out."); return nil; }
    NSUserDefaults *defaults = NSUserDefaults.standardUserDefaults;
    NSDictionary<NSString *, NSData *> *bindings = [defaults dictionaryForKey:@"RiseOn.Data.Cloud.Identities"] ?: @{};
    for (NSString *revision in bindings) {
        NSKeyedUnarchiver *unarchiver = [[NSKeyedUnarchiver alloc] initForReadingFromData:bindings[revision] error:error];
        if (unarchiver == nil) return nil;
        unarchiver.requiresSecureCoding = NO;
        id previous = [unarchiver decodeObjectForKey:NSKeyedArchiveRootObjectKey]; [unarchiver finishDecoding];
        if (error && *error) return nil;
        if ([previous isEqual:token]) return revision;
    }
    NSData *data = [NSKeyedArchiver archivedDataWithRootObject:token requiringSecureCoding:NO error:error]; if (data == nil) return nil;
    NSString *revision = NSUUID.UUID.UUIDString; NSMutableDictionary *updated = [bindings mutableCopy]; updated[revision] = data;
    // Opaque tokens stay local; stable revisions recognize an account that returns after a switch.
    [defaults setObject:updated forKey:@"RiseOn.Data.Cloud.Identities"];
    return revision;
}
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
        // Successful GameKit enumeration is the provenance; Apple does not expose network freshness.
        if (games.count == 0) { completed(@{@"context": @"apple-enumerated-empty", @"missing": @YES, @"conflict": @NO, @"copies": @[]}, games, nil); return; }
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
            completed(@{@"context": context, @"missing": @NO, @"conflict": @(games.count > 1), @"copies": copies}, games, nil);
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
    ROCChoose(rocDialog, rocDialogRequest, @"defer");
}); }
extern "C" void ROCCloudStop(void) {
    ++rocSession; ++rocGeneration; rocListener = nil;
    // Domain teardown drops native callbacks; managed Dispose completes its own waiters.
    [rocRequests removeAllObjects];
    if (rocObserver) { [GKLocalPlayer.localPlayer unregisterListener:rocObserver]; [NSNotificationCenter.defaultCenter removeObserver:rocObserver]; rocObserver = nil; }
    UIAlertController *dialog = rocDialog; rocDialog = nil; rocDialogRequest = nil;
    [dialog dismissViewControllerAnimated:NO completion:nil];
}
extern "C" void ROCCloudRun(int operation, const char *name, const char *arguments, ROCCloudCallback callback) {
    NSString *method = [NSString stringWithUTF8String:name]; NSData *data = [[NSString stringWithUTF8String:arguments] dataUsingEncoding:NSUTF8StringEncoding];
    NSError *parseError; NSDictionary *input = [NSJSONSerialization JSONObjectWithData:data options:0 error:&parseError];
    if (parseError) { ROCReply(operation, callback, nil, parseError, @"Configuration", NO); return; }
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
        if (requestGeneration != rocGeneration) { ROCFinish(request, nil, ROCError(@"iCloud identity changed before dispatch."), @"StaleContext"); return; }
        if ([method isEqualToString:@"choose"]) {
            UIViewController *presenter = ROCPresenter();
            if (rocDialog || presenter == nil || [presenter isKindOfClass:UIAlertController.class]) { ROCFinish(request, nil, ROCError(@"Native dialog is busy or unavailable."), @"ViewError"); return; }
            NSArray *clouds = input[@"cloud"]; __block NSInteger selected = NSNotFound;
            void (^show)(void) = ^{
                NSMutableString *message = [NSMutableString stringWithFormat:@"Máy này\n%@", input[@"local"]];
                for (NSUInteger index = 0; index < clouds.count; index++) [message appendFormat:@"\n\nĐám mây %lu\n%@", (unsigned long)(index + 1), clouds[index][@"text"]];
                UIAlertController *dialog = [UIAlertController alertControllerWithTitle:input[@"title"] message:message preferredStyle:UIAlertControllerStyleAlert]; rocDialog = dialog; rocDialogRequest = request; __weak UIAlertController *weakDialog = dialog;
                UIAlertAction *local = [UIAlertAction actionWithTitle:@"Máy này" style:UIAlertActionStyleDefault handler:^(UIAlertAction *action) { ROCChoose(weakDialog, request, @"local"); }]; local.enabled = [input[@"available"] boolValue]; [dialog addAction:local];
                // Each cloud version is selectable; invalid versions remain visible with their issue.
                for (NSUInteger index = 0; index < clouds.count; index++) {
                    UIAlertAction *cloud = [UIAlertAction actionWithTitle:clouds.count == 1 ? @"Đám mây" : [NSString stringWithFormat:@"Đám mây %lu", (unsigned long)(index + 1)] style:UIAlertActionStyleDefault handler:^(UIAlertAction *action) { selected = index; ROCChoose(weakDialog, request, [@(selected) stringValue]); }];
                    cloud.enabled = [clouds[index][@"available"] boolValue]; [dialog addAction:cloud];
                }
                [dialog addAction:[UIAlertAction actionWithTitle:@"Để sau" style:UIAlertActionStyleCancel handler:^(UIAlertAction *action) { ROCChoose(weakDialog, request, @"defer"); }]];
                [presenter presentViewController:dialog animated:YES completion:nil];
            }; show(); return;
        }
        if ([method isEqualToString:@"identitySet"]) {
            // ROCIdentity is a device-local UUID recognizing an opaque ubiquity token.
            // It is useful for local switch fencing but is NOT a cross-device cloud principal.
            // Do not put it in whole-save-set codec ownership or silently replace it by a player ID.
            ROCFinish(request, nil, ROCError(@"A stable cross-device iCloud principal binding is not installed. Whole-save recovery is unsupported on this GameKit bridge."), @"Unsupported"); return;
        }
        NSError *identityError; NSString *identity = ROCIdentity(&identityError);
        if (identity == nil) { ROCFinish(request, nil, identityError, @"Unavailable"); return; }
        if ([method isEqualToString:@"identity"]) { ROCFinish(request, identity, nil, nil); return; }
        NSString *player = GKLocalPlayer.localPlayer.gamePlayerID;
        BOOL wholeSet = [method isEqualToString:@"readSet"];
        if (wholeSet && (!GKLocalPlayer.localPlayer.isAuthenticated || ![player isEqualToString:input[@"player"]] || ![identity isEqualToString:input[@"principal"]])) {
            ROCFinish(request, nil, ROCError(@"Native player or iCloud identity changed before read."), @"OwnerMismatch"); return;
        }
        NSUInteger generation = rocGeneration;
        ROCRead(input[@"filename"], ^(NSDictionary *remote, NSArray<GKSavedGame *> *games, NSError *error) { dispatch_async(dispatch_get_main_queue(), ^{
            if (rocRequests[@(operation)] != request) return;
            if (error) { ROCFinish(request, nil, error, ROCReadCode(error)); return; }
            NSError *checkError; NSString *after = ROCIdentity(&checkError);
            if (generation != rocGeneration || ![identity isEqualToString:after]) { ROCFinish(request, nil, checkError ?: ROCError(@"iCloud identity changed."), @"StaleContext"); return; }
            if (wholeSet && (!GKLocalPlayer.localPlayer.isAuthenticated || ![player isEqualToString:GKLocalPlayer.localPlayer.gamePlayerID])) {
                ROCFinish(request, nil, ROCError(@"Native player changed during read."), @"OwnerMismatch"); return;
            }
            if ([method isEqualToString:@"read"] || wholeSet) {
                NSString *json = [[NSString alloc] initWithData:[NSJSONSerialization dataWithJSONObject:remote options:0 error:nil] encoding:NSUTF8StringEncoding]; ROCFinish(request, json, nil, nil); return;
            }
            if (![method isEqualToString:@"write"]) { ROCFinish(request, nil, ROCError(@"Unknown operation."), @"Configuration"); return; }
            NSString *owner = [@"IOS:" stringByAppendingString:GKLocalPlayer.localPlayer.gamePlayerID];
            if (!GKLocalPlayer.localPlayer.isAuthenticated || ![owner isEqualToString:input[@"owner"]] || ![identity isEqualToString:input[@"identity"]]) { ROCFinish(request, nil, ROCError(@"Native player or iCloud identity changed."), @"OwnerMismatch"); return; }
            if (![remote[@"context"] isEqualToString:input[@"context"]]) { ROCFinish(request, nil, ROCError(@"Remote context changed."), @"StaleContext"); return; }
            NSData *payload = [[NSData alloc] initWithBase64EncodedString:input[@"data"] options:0];
            if (payload == nil) { ROCFinish(request, nil, ROCError(@"Invalid remote bytes."), @"Configuration"); return; }
            void (^written)(NSError *) = ^(NSError *writeError) { dispatch_async(dispatch_get_main_queue(), ^{
                if (rocRequests[@(operation)] != request) return;
                NSError *finalError; NSString *finalIdentity = ROCIdentity(&finalError);
                BOOL changed = generation != rocGeneration || ![identity isEqualToString:finalIdentity] || ![owner isEqualToString:[@"IOS:" stringByAppendingString:GKLocalPlayer.localPlayer.gamePlayerID]];
                ROCFinish(request, @"accepted", writeError ?: finalError ?: (changed ? ROCError(@"Identity changed after dispatch.") : nil), writeError || changed ? @"UnknownOutcome" : nil);
            }); };
            request.dispatched = YES;
            if (games.count > 1) [GKLocalPlayer.localPlayer resolveConflictingSavedGames:games withData:payload completionHandler:^(NSArray<GKSavedGame *> *resolved, NSError *resolveError) { written(resolveError); }];
            else [GKLocalPlayer.localPlayer saveGameData:payload withName:input[@"filename"] completionHandler:^(GKSavedGame *saved, NSError *saveError) { written(saveError); }];
        }); });
    });
}
