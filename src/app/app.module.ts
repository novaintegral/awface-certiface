import { BrowserModule } from '@angular/platform-browser';
import { NgModule } from '@angular/core';
import { HTTP_INTERCEPTORS, HttpClientModule } from '@angular/common/http';
import { FormsModule } from '@angular/forms';

import { AppRoutingModule } from './app-routing.module';
import { AppComponent } from './app.component';
import { HomeComponent } from './home/home.component';
import { AppkeyComponent } from './appkey/appkey.component';
import { Liveness2dComponent } from './liveness2d/liveness2d.component';
import { Liveness3dComponent } from './liveness3d/liveness3d.component';
import { SenddocumentComponent } from './senddocument/senddocument.component';
import { FaceTecSDK as FaceTecSDKType } from 'src/assets/core-sdk/FaceTecSDK.js/FaceTecSDK';
import { SendDigitalCnhComponent } from './send-digital-cnh/send-digital-cnh.component';
import { IproovComponent } from './iproov/iproov.component';
import { FacetecV10Component } from './facetec-v10/facetec-v10.component';
import { FacetecV9Component } from './facetec-v9/facetec-v9.component';
import { JourneyEngineComponent } from './journey-engine/journey-engine.component';
import { JourneyComponent } from './journey/journey.component';
import { JourneyLaunchComponent } from './journey-launch/journey-launch.component';
import { JourneyCompletionComponent } from './journey-completion/journey-completion.component';
import { JourneyDocumentComponent } from './journey-document/journey-document.component';
import { DocumentCameraComponent } from './journey-document/document-camera.component';
import { AdminLoginComponent } from './admin/admin-login.component';
import { AdminTenantsComponent } from './admin/admin-tenants.component';
import { AdminReviewComponent } from './admin/admin-review.component';
import { AdminUsersComponent } from './admin/admin-users.component';
import { AwfaceAuthInterceptor } from './awface/awface-auth.interceptor';

@NgModule({
  declarations: [
    AppComponent,
    HomeComponent,
    AppkeyComponent,
    Liveness2dComponent,
    Liveness3dComponent,
    SenddocumentComponent,
    SendDigitalCnhComponent,
    SenddocumentComponent,
    IproovComponent,
    FacetecV10Component,
    FacetecV9Component,
    JourneyEngineComponent,
    JourneyComponent,
    JourneyLaunchComponent,
    JourneyCompletionComponent,
    JourneyDocumentComponent,
    DocumentCameraComponent,
    AdminLoginComponent,
    AdminTenantsComponent,
    AdminReviewComponent,
    AdminUsersComponent
  ],
  imports: [
    BrowserModule,
    AppRoutingModule,
    HttpClientModule,
    FormsModule
  ],
  providers: [
    { provide: HTTP_INTERCEPTORS, useClass: AwfaceAuthInterceptor, multi: true }
  ],
  bootstrap: [AppComponent]
})
export class AppModule { }

declare global {
  const FaceTecSDK: typeof FaceTecSDKType;
}
