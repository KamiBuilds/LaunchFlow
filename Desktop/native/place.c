// Run in a separate process so a display disconnect cannot terminate the vault.
#include <X11/Xlib.h>
#include <X11/Xatom.h>
#include <unistd.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <limits.h>

static int ignore_error(Display *d, XErrorEvent *e) { (void)d; (void)e; return 0; }
static int matches(Display *d, Window w, const char *marker, const char *bundle) {
    Atom type;
    int format;
    unsigned long n, rest;
    unsigned char *data = NULL;
    if (XGetWindowProperty(d,w,XInternAtom(d,"_NET_WM_NAME",False),0,512,False,
        AnyPropertyType,&type,&format,&n,&rest,&data)!=Success || !data) return 0;
    int found = format==8 && strstr((char*)data,marker)!=NULL;
    XFree(data);
    if (!found) return 0;
    data=NULL;
    if (XGetWindowProperty(d,w,XInternAtom(d,"_NET_WM_PID",False),0,1,False,
        XA_CARDINAL,&type,&format,&n,&rest,&data)!=Success || !data) return 0;
    unsigned long pid=(n==1 && format==32)? *(unsigned long*)data:0;
    XFree(data);
    char path[80], actual[PATH_MAX];
    snprintf(path,sizeof path,"/proc/%lu/exe",pid);
    if (!pid || !realpath(path,actual) || strncmp(actual,bundle,strlen(bundle)) ||
        actual[strlen(bundle)]!='/') return 0;
    const char *name=strrchr(actual,'/');
    return name && (!strcmp(name,"/firefox") || !strcmp(name,"/firefox-bin"));
}

static void scan(Display *d, Window parent, const char *marker, const char *bundle,
                 int depth, Window *match, int *count) {
    Window root,ancestor,*children=NULL;
    unsigned int n=0;
    if (!XQueryTree(d,parent,&root,&ancestor,&children,&n)) return;
    for (unsigned int i=0;i<n;++i) {
        XWindowAttributes attr;
        if (!XGetWindowAttributes(d,children[i],&attr) || attr.map_state!=IsViewable) continue;
        if (matches(d,children[i],marker,bundle)) { *match=children[i]; ++*count; }
        else if (depth>0) scan(d,children[i],marker,bundle,depth-1,match,count);
    }
    if (children) XFree(children);
}

int main(int argc, char **argv) {
    char bundle[PATH_MAX];
    if (argc!=7 || !realpath(argv[2],bundle)) return 2;
    Display *d=XOpenDisplay(NULL);
    if (!d) return 3;
    XSetErrorHandler(ignore_error);
    Window root=DefaultRootWindow(d),win=None;
    int x=atoi(argv[3]),y=atoi(argv[4]),width=atoi(argv[5]),height=atoi(argv[6]);
    if (width<100 || height<100) return 4;
    for (int i=0;i<15;i++) {
        int count=0;
        scan(d,root,argv[1],bundle,2,&win,&count);
        if (count>1) return 5;
        if (count==1) break;
        usleep(60000);
    }
    if (!win || !matches(d,win,argv[1],bundle)) return 6;
    XEvent msg={0};
    msg.xclient.type=ClientMessage;
    msg.xclient.window=win;
    msg.xclient.message_type=XInternAtom(d,"_NET_WM_STATE",False);
    msg.xclient.format=32;
    msg.xclient.data.l[1]=XInternAtom(d,"_NET_WM_STATE_MAXIMIZED_VERT",False);
    msg.xclient.data.l[2]=XInternAtom(d,"_NET_WM_STATE_MAXIMIZED_HORZ",False);
    msg.xclient.data.l[3]=1;
    XSendEvent(d,root,False,SubstructureRedirectMask|SubstructureNotifyMask,&msg);
    XFlush(d);
    usleep(90000);
    if (!matches(d,win,argv[1],bundle)) return 7;
    XMoveResizeWindow(d,win,x,y,width,height);
    XFlush(d);
    usleep(140000);
    int left,top;
    Window child;
    XWindowAttributes a;
    if (!XGetWindowAttributes(d,win,&a) || !XTranslateCoordinates(d,win,root,0,0,&left,&top,&child)) return 8;
    int cx=left+a.width/2,cy=top+a.height/2;
    if (cx<x || cx>=x+width || cy<y || cy>=y+height) return 9;
    msg.xclient.data.l[0]=1;
    XSendEvent(d,root,False,SubstructureRedirectMask|SubstructureNotifyMask,&msg);
    XSync(d,False);
    XCloseDisplay(d);
    return 0;
}
