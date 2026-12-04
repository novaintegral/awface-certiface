import { NgModule, Component } from '@angular/core';
import { Routes, RouterModule } from '@angular/router';
import { HomeComponent } from './home/home.component';
import { AppkeyComponent } from './appkey/appkey.component';
import { Liveness2dComponent } from './liveness2d/liveness2d.component';
import { Liveness3dComponent } from './liveness3d/liveness3d.component';
import { SenddocumentComponent } from './senddocument/senddocument.component';
import { SendDigitalCnhComponent } from './send-digital-cnh/send-digital-cnh.component';
import { IproovComponent } from './iproov/iproov.component';
import { FacetecV10Component } from './facetec-v10/facetec-v10.component';
import { JourneyEngineComponent } from './journey-engine/journey-engine.component';
import { JourneyComponent } from './journey/journey.component';
import { JourneyLaunchComponent } from './journey-launch/journey-launch.component';
import { JourneyCompletionComponent } from './journey-completion/journey-completion.component';
import { JourneyDocumentComponent } from './journey-document/journey-document.component';
import { AdminLoginComponent } from './admin/admin-login.component';
import { AdminTenantsComponent } from './admin/admin-tenants.component';
import { AdminReviewComponent } from './admin/admin-review.component';
import { AdminUsersComponent } from './admin/admin-users.component';
import { adminGuard, adminRoleGuard } from './admin/admin.guard';

const routes: Routes = [
  {
    path: '',
    redirectTo: 'journey-start',
    pathMatch: 'full',
  },
  {
    path: 'journey-start',
    component: JourneyComponent,
  },
  {
    path: 'journey-launch',
    component: JourneyLaunchComponent,
  },
  {
    path: 'appkey',
    component: AppkeyComponent,
  },
  {
    path: 'admin',
    component: AdminLoginComponent,
  },
  {
    path: 'admin/tenants',
    component: AdminTenantsComponent,
    canActivate: [adminRoleGuard],
  },
  {
    path: 'admin/users',
    component: AdminUsersComponent,
    canActivate: [adminRoleGuard],
  },
  {
    path: 'admin/review',
    component: AdminReviewComponent,
    canActivate: [adminGuard],
  },
  {
    path: 'home',
    component: HomeComponent,
  },
  {
    path: 'liveness-2d',
    component: Liveness2dComponent,
  },
  {
    path: 'liveness-3d',
    component: Liveness3dComponent,
  },
  {
    path: 'journey',
    component: JourneyEngineComponent,
  },
  {
    path: 'journey-completion',
    component: JourneyCompletionComponent,
  },
  {
    path: 'journey-document',
    component: JourneyDocumentComponent,
  },
  {
    path: 'send-document',
    component: SenddocumentComponent,
  },
  {
    path: 'send-digital-cnh',
    component: SendDigitalCnhComponent,
  },
  {
    path: 'liveness-iproov',
    component: IproovComponent
  }
];

@NgModule({
  imports: [RouterModule.forRoot(routes, { useHash: true })],
  exports: [RouterModule],
})
export class AppRoutingModule {}
