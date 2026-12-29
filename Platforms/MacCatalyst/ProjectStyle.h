// AppKit drawing shared by the project picker and its native buttons.
#import <AppKit/AppKit.h>

@interface AUMSheetTheme : NSObject
@property BOOL codex, light;
@property(strong) NSColor *canvas, *surface, *outline, *title, *body, *muted, *ink, *warning;
@property(strong) NSColor *drawer, *accent, *secondary, *start, *end, *spark;
@end

static NSColor *Palette(NSDictionary *colors, NSString *key) {
    unsigned value = 0;
    NSScanner *scanner = [NSScanner scannerWithString:colors[key]];
    [scanner scanString:@"#" intoString:nil];
    [scanner scanHexInt:&value];
    return [NSColor colorWithSRGBRed:((value >> 16) & 255)/255.0 green:((value >> 8) & 255)/255.0
        blue:(value & 255)/255.0 alpha:1];
}

@implementation AUMSheetTheme
- (instancetype)initWithOptions:(NSDictionary *)options {
    if ((self = [super init])) {
        _codex = [options[@"codex"] boolValue];
        _light = [options[@"light"] boolValue];
        NSString *provider = _codex ? @"Codex" : @"Antigravity";
        NSString *launch = _codex ? @"CodexLaunch" : @"AgyLaunch";
        _canvas = Palette(options, @"Canvas");
        _surface = Palette(options, @"Surface");
        _outline = Palette(options, @"Outline");
        _title = Palette(options, @"TextPrimary");
        _body = Palette(options, @"TextSecondary");
        _muted = Palette(options, @"TextMuted");
        _ink = Palette(options, @"AgentLaunchText");
        _warning = Palette(options, @"Warning");
        _drawer = Palette(options, [provider stringByAppendingString:@"Drawer"]);
        _accent = Palette(options, [provider stringByAppendingString:@"Accent"]);
        _secondary = Palette(options, [provider stringByAppendingString:@"Secondary"]);
        _start = Palette(options, [launch stringByAppendingString:@"Start"]);
        _end = Palette(options, [launch stringByAppendingString:@"End"]);
        _spark = Palette(options, [launch stringByAppendingString:@"Spark"]);
    }
    return self;
}
@end

static NSColor *Alpha(NSColor *color, CGFloat a) { return [color colorWithAlphaComponent:a]; }
static NSColor *Blend(NSColor *a, NSColor *b, CGFloat t) { return [a blendedColorWithFraction:t ofColor:b]; }
static NSBezierPath *RoundRect(NSRect rect, CGFloat r) {
    return [NSBezierPath bezierPathWithRoundedRect:rect xRadius:r yRadius:r];
}
static void Edge(NSBezierPath *shape, NSColor *color) {
    [color setStroke]; shape.lineWidth = 1; [shape stroke];
}
static void Glow(NSColor *color, NSPoint center, CGFloat r) {
    NSGradient *g = [[NSGradient alloc] initWithStartingColor:color endingColor:Alpha(color,0)];
    [g drawFromCenter:center radius:0 toCenter:center radius:r options:0];
}
static void Spark(NSPoint c, CGFloat r, NSColor *color) {
    NSBezierPath *s = [NSBezierPath bezierPath];
    [s moveToPoint:NSMakePoint(c.x,c.y+r)];
    for (int i=1; i<=4; i++) {
        double a = i * M_PI_2;
        NSPoint corner = NSMakePoint(c.x+sin(a)*r,c.y+cos(a)*r);
        NSPoint k = NSMakePoint(c.x+sin(a-M_PI_4)*r*.24,c.y+cos(a-M_PI_4)*r*.24);
        [s curveToPoint:corner controlPoint1:k controlPoint2:k];
    }
    [color setFill]; [s fill];
}
static void AgentMark(AUMSheetTheme *t, NSPoint c, CGFloat unit) {
    if (t.codex) {
        NSBezierPath *p = [NSBezierPath bezierPath];
        [p moveToPoint:NSMakePoint(c.x-unit*.8,c.y+unit*.58)];
        [p lineToPoint:NSMakePoint(c.x-unit*.22,c.y)];
        [p lineToPoint:NSMakePoint(c.x-unit*.8,c.y-unit*.58)];
        [p moveToPoint:NSMakePoint(c.x+unit*.1,c.y-unit*.58)];
        [p lineToPoint:NSMakePoint(c.x+unit*.83,c.y-unit*.58)];
        p.lineWidth = unit*.23; p.lineCapStyle = NSLineCapStyleRound;
        p.lineJoinStyle = NSLineJoinStyleRound;
        [t.spark setStroke]; [p stroke];
    } else {
        Spark(NSMakePoint(c.x-unit*.15,c.y-unit*.12),unit*.91,t.spark);
        Spark(NSMakePoint(c.x+unit*.6,c.y+unit*.55),unit*.39,t.ink);
    }
}
static void Enamel(AUMSheetTheme *t, NSRect rect, CGFloat radius, BOOL hover) {
    NSBezierPath *shape = RoundRect(NSInsetRect(rect,.5,.5),radius);
    NSGradient *base = [[NSGradient alloc] initWithStartingColor:t.start endingColor:t.end];
    [base drawInBezierPath:shape angle:-18];
    NSGradient *glass = [[NSGradient alloc] initWithStartingColor:Alpha(t.ink,hover?.25:.14)
        endingColor:Alpha(t.ink,hover?.05:0)];
    [glass drawInBezierPath:shape angle:-90];
    Edge(shape,Alpha(t.spark,hover?.85:.43));
}

// A layered folder, drawn at the display scale. The small badge repeats the
// launcher mark. No bitmap assets or continuously running animation.
static void FolderIllustration(AUMSheetTheme *t, NSPoint center) {
    [NSGraphicsContext saveGraphicsState];
    NSAffineTransform *tr = NSAffineTransform.transform;
    [tr translateXBy:center.x yBy:center.y]; [tr concat];
    Glow(Alpha(t.accent,t.light?.13:.17),NSZeroPoint,110);
    for (NSInteger i=0;i<2;i++) {
        [NSGraphicsContext saveGraphicsState];
        NSAffineTransform *angle = NSAffineTransform.transform;
        [angle rotateByDegrees:i ? -13 : 13]; [angle concat];
        NSBezierPath *ring = [NSBezierPath bezierPathWithOvalInRect:NSMakeRect(-126,-35,252,70)];
        Edge(ring, Alpha(t.accent,i?.13:.24));
        NSPoint dot = NSMakePoint(i ? -109 : 109,17.5);
        Glow(Alpha(t.secondary,.35),dot,10);
        [t.secondary setFill]; [[NSBezierPath bezierPathWithOvalInRect:NSMakeRect(dot.x-2,dot.y-2,4,4)] fill];
        [NSGraphicsContext restoreGraphicsState];
    }
    Spark(NSMakePoint(-80,29),6,t.accent);
    Spark(NSMakePoint(79,-19),5,t.secondary);
    Spark(NSMakePoint(96,32),3,t.light?t.accent:t.spark);
    Spark(NSMakePoint(-104,-10),3,t.secondary);
    NSColor *rim = Blend(t.accent,t.ink,t.light?.38:.14);
    NSColor *face = Blend(t.start,rim,.62);
    [NSGraphicsContext saveGraphicsState];
    NSShadow *shadow = [NSShadow new];
    shadow.shadowColor = Alpha(t.start,.44); shadow.shadowBlurRadius = 17;
    shadow.shadowOffset = NSMakeSize(0,-7); [shadow set];
    NSBezierPath *back = RoundRect(NSMakeRect(-50,-32,100,61),10);
    [back appendBezierPath:RoundRect(NSMakeRect(-50,10,43,28),9)];
    [t.start setFill]; [back fill];
    [NSGraphicsContext restoreGraphicsState];
    [[[NSGradient alloc] initWithStartingColor:rim endingColor:t.start] drawInBezierPath:back angle:-95];
    for (int i=0;i<2;i++) {
        [NSGraphicsContext saveGraphicsState];
        NSAffineTransform *tilt = NSAffineTransform.transform;
        [tilt rotateByDegrees:i ? -6 : 8]; [tilt concat];
        NSBezierPath *paper = RoundRect(NSMakeRect(-39,-17,78,i?48:54),5);
        [Blend(rim,t.ink,i?.88:.47) setFill]; [paper fill];
        NSBezierPath *line = RoundRect(NSMakeRect(-29,21,36,3),1.5);
        [Alpha(t.start,.25) setFill]; [line fill];
        [NSGraphicsContext restoreGraphicsState];
    }
    NSBezierPath *front = RoundRect(NSMakeRect(-53,-35,106,51),10);
    [[[NSGradient alloc] initWithStartingColor:Blend(face,t.ink,.23) endingColor:Blend(t.end,face,.22)]
        drawInBezierPath:front angle:-74];
    Edge(front,Alpha(t.ink,.39));
    AgentMark(t,NSMakePoint(0,-9),14);
    [NSGraphicsContext restoreGraphicsState];
}

@interface AUMProjectCanvas : NSView
@property(strong) AUMSheetTheme *theme;
@property BOOL empty;
@end
@implementation AUMProjectCanvas
- (void)drawRect:(NSRect)dirty {
    AUMSheetTheme *t = self.theme;
    CGFloat w = self.bounds.size.width, h = self.bounds.size.height;
    [t.canvas setFill]; NSRectFill(self.bounds);
    Glow(Alpha(t.drawer,.95),NSMakePoint(47,h-26),w*.82);
    Glow(Alpha(t.accent,t.light?.09:.105),NSMakePoint(w*.73,h+12),w*.47);
    Glow(Alpha(t.secondary,t.light?.06:.08),NSMakePoint(w,h-60),155);
    // Fine strands of light across the header, fading out before the text.
    for (int i=0; i<12; i++) {
        NSBezierPath *curve = [NSBezierPath bezierPath];
        [curve moveToPoint:NSMakePoint(w-254,h+20)];
        [curve curveToPoint:NSMakePoint(w+20,h-5-i*1.7)
            controlPoint1:NSMakePoint(w-115,h-105-i*3) controlPoint2:NSMakePoint(w-95,h+69-i*3)];
        Edge(curve,Alpha(t.accent,.042+.008*i));
    }
    Enamel(t,NSMakeRect(24,h-68,44,44),13,NO);
    AgentMark(t,NSMakePoint(46,h-46),12.5);
    if (self.empty) FolderIllustration(t,NSMakePoint(w/2,h-150));
}
@end

// Custom chrome with standard AppKit action handling, Return/Escape and VoiceOver.
typedef NS_ENUM(NSInteger, AUMButtonStyle) { AUMPrimary, AUMSecondary, AUMClose, AUMIcon, AUMRow };
@interface AUMProjectButton : NSButton
@property(strong) AUMSheetTheme *theme;
@property AUMButtonStyle style;
@property(copy) NSString *symbol;
@property BOOL hovered;
@property(strong) NSTrackingArea *hoverArea;
@end

@implementation AUMProjectButton
- (void)updateTrackingAreas {
    [super updateTrackingAreas];
    if (self.hoverArea) [self removeTrackingArea:self.hoverArea];
    self.hoverArea = [[NSTrackingArea alloc] initWithRect:NSZeroRect
        options:NSTrackingMouseEnteredAndExited|NSTrackingActiveInKeyWindow|NSTrackingInVisibleRect owner:self userInfo:nil];
    [self addTrackingArea:self.hoverArea];
}
- (void)mouseEntered:(NSEvent *)event { self.hovered = YES; self.needsDisplay = YES; }
- (void)mouseExited:(NSEvent *)event { self.hovered = NO; self.needsDisplay = YES; }
- (void)resetCursorRects {
    if (self.enabled) [self addCursorRect:self.bounds cursor:NSCursor.pointingHandCursor];
}
- (void)drawRect:(NSRect)dirty {
    AUMSheetTheme *t = self.theme;
    NSRect r = self.bounds;
    BOOL pressed = self.cell.isHighlighted, hover = self.hovered && self.enabled;
    BOOL primary = self.style == AUMPrimary;
    NSColor *ink = primary ? t.ink : self.style == AUMSecondary ? t.accent : t.body;
    if (!self.enabled) ink = Alpha(ink,.48);
    NSBezierPath *base = RoundRect(NSInsetRect(r,.5,.5),self.style == AUMClose ? NSHeight(r)/2 : 10);
    if (primary) Enamel(t,r,11,hover);
    else if (self.style == AUMSecondary || self.style == AUMClose || hover || pressed) {
        [Alpha(t.accent,hover?.18:.09) setFill]; [base fill];
        if (self.style == AUMSecondary) Edge(base,Alpha(t.accent,hover?.40:.16));
    }
    if (pressed) { [Alpha(t.canvas,.22) setFill]; [base fill]; }
    if (self.style == AUMRow) return;
    NSDictionary *attrs = @{NSFontAttributeName:[NSFont systemFontOfSize:primary?14:13 weight:NSFontWeightSemibold],
                            NSForegroundColorAttributeName:ink};
    NSSize sz = [self.title sizeWithAttributes:attrs];
    CGFloat icon = self.symbol ? 14 : 0, gap = sz.width && icon ? 7 : 0;
    CGFloat x = round((NSWidth(r)-icon-gap-sz.width)/2), y = NSMidY(r);
    if (self.symbol) {
        NSBezierPath *path = [NSBezierPath bezierPath];
        [ink setStroke]; [ink setFill]; path.lineWidth = 1.65; path.lineCapStyle = NSLineCapStyleRound;
        x += icon/2;
        if ([self.symbol isEqual:@"play"]) {
            [path moveToPoint:NSMakePoint(x-4,y-6)]; [path lineToPoint:NSMakePoint(x+6,y)];
            [path lineToPoint:NSMakePoint(x-4,y+6)]; [path closePath]; [path fill];
        } else if ([self.symbol isEqual:@"x"]) {
            [path moveToPoint:NSMakePoint(x-4,y-4)]; [path lineToPoint:NSMakePoint(x+4,y+4)];
            [path moveToPoint:NSMakePoint(x+4,y-4)]; [path lineToPoint:NSMakePoint(x-4,y+4)];
        } else {
            [path moveToPoint:NSMakePoint(x-5,y)]; [path lineToPoint:NSMakePoint(x+5,y)];
            if ([self.symbol isEqual:@"+"]) {
                [path moveToPoint:NSMakePoint(x,y-5)]; [path lineToPoint:NSMakePoint(x,y+5)];
            }
        }
        [path stroke]; x += icon/2+gap;
    }
    [self.title drawAtPoint:NSMakePoint(x,round(y-sz.height/2)) withAttributes:attrs];
}
@end
